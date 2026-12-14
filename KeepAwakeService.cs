using System.Runtime.InteropServices;
using Jellyfin.Plugin.KeepAwake.Configuration;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KeepAwake;

/// <summary>
/// Watches Jellyfin's sessions and holds a macOS power assertion while anything is streaming.
/// </summary>
/// <remarks>
/// Session events give an immediate reaction. A periodic poll is the safety net for missed events
/// and drives the time-based rules: the pause timeout and the release delay.
/// </remarks>
public sealed class KeepAwakeService : IHostedService, IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);

    // If lid-closed mode can't be switched (usually: the sudo rule isn't installed), wait this long before retrying.
    private static readonly TimeSpan LidClosedRetryInterval = TimeSpan.FromMinutes(10);

    private const string LidClosedSetupHint =
        "Do the one-time setup at https://github.com/zholmes1/jellyfin-plugin-keepawake#lid-closed-mode, "
        + "or turn off \"Keep awake with the lid closed\" in the plugin settings";

    private readonly ISessionManager _sessionManager;
    private readonly ILogger<KeepAwakeService> _logger;
    private readonly TimeProvider _time;
    private readonly Func<PluginConfiguration> _getConfig;
    private readonly ISleepControl _sleepControl;
    private readonly object _lock = new();

    // Session ID -> when we first saw it paused. Jellyfin doesn't record a pause timestamp itself.
    private readonly Dictionary<string, DateTimeOffset> _pausedSince = [];
    private readonly List<uint> _heldAssertions = [];

    private string? _heldName;
    private bool _heldIncludesSystemSleep;
    private DateTimeOffset? _idleSince;
    private ITimer? _timer;
    private bool _running;
    private bool _lidClosedEngaged;
    private DateTimeOffset _lidClosedRetryAfter = DateTimeOffset.MinValue;

    /// <summary>Initializes a new instance of the <see cref="KeepAwakeService"/> class.</summary>
    public KeepAwakeService(ISessionManager sessionManager, ILogger<KeepAwakeService> logger)
        : this(
            sessionManager,
            logger,
            TimeProvider.System,
            () => Plugin.Instance?.Configuration ?? new PluginConfiguration(),
            new PmsetSleepControl())
    {
    }

    // Test seam: lets time, configuration and pmset be faked. DI only sees the public constructor.
    internal KeepAwakeService(
        ISessionManager sessionManager,
        ILogger<KeepAwakeService> logger,
        TimeProvider timeProvider,
        Func<PluginConfiguration> getConfig,
        ISleepControl sleepControl)
    {
        _sessionManager = sessionManager;
        _logger = logger;
        _time = timeProvider;
        _getConfig = getConfig;
        _sleepControl = sleepControl;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsMacOS())
        {
            _logger.LogWarning(
                "macOS Keep Awake only works on macOS; this server runs {OS}. The plugin will do nothing",
                RuntimeInformation.OSDescription);
            return Task.CompletedTask;
        }

        lock (_lock)
        {
            _running = true;

            if (_getConfig().KeepAwakeWithLidClosed)
            {
                // Clear a flag a previous run may have left set, and find out now whether the sudo rule works.
                var error = _sleepControl.SetSleepDisabled(false);
                if (error is not null)
                {
                    _logger.LogWarning("Lid-closed mode won't work: {Error}. {Hint}", error, LidClosedSetupHint);
                }
            }
        }

        _sessionManager.PlaybackStart += OnSessionChanged;
        _sessionManager.PlaybackProgress += OnSessionChanged;
        _sessionManager.PlaybackStopped += OnSessionChanged;
        _sessionManager.SessionEnded += OnSessionChanged;
        _timer = _time.CreateTimer(_ => SafeEvaluate(), null, TimeSpan.Zero, PollInterval);

        _logger.LogInformation("macOS Keep Awake started; the Mac will stay awake while media is streaming");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        Shutdown();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose() => Shutdown();

    private void Shutdown()
    {
        _sessionManager.PlaybackStart -= OnSessionChanged;
        _sessionManager.PlaybackProgress -= OnSessionChanged;
        _sessionManager.PlaybackStopped -= OnSessionChanged;
        _sessionManager.SessionEnded -= OnSessionChanged;
        _timer?.Dispose();
        _timer = null;

        lock (_lock)
        {
            // A timer tick or event may still be in flight. _running stops it from re-acquiring.
            _running = false;
            ReleaseAll("Jellyfin is shutting down");

            if (_lidClosedEngaged)
            {
                var error = _sleepControl.SetSleepDisabled(false);
                _lidClosedEngaged = false;
                if (error is null)
                {
                    _logger.LogInformation("Lid-closed mode off (Jellyfin is shutting down)");
                }
                else
                {
                    _logger.LogError("Could not turn lid-closed mode off: {Error}. Run: sudo pmset -a disablesleep 0", error);
                }
            }

            _sleepControl.Dispose();
        }
    }

    private void OnSessionChanged(object? sender, EventArgs e) => SafeEvaluate();

    private void SafeEvaluate()
    {
        // Runs on timer and event threads. An unhandled exception on a timer thread would kill the server.
        try
        {
            lock (_lock)
            {
                if (_running)
                {
                    Evaluate();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "macOS Keep Awake failed to update the sleep assertion");
        }
    }

    private void Evaluate()
    {
        var config = _getConfig();
        var now = _time.GetUtcNow();
        var pausedTimeout = TimeSpan.FromMinutes(Math.Max(0, config.PausedTimeoutMinutes));
        var releaseDelay = TimeSpan.FromMinutes(Math.Max(0, config.ReleaseDelayMinutes));

        var streaming = new List<SessionInfo>();
        var playingIds = new HashSet<string>();

        foreach (var session in _sessionManager.Sessions)
        {
            if (session.NowPlayingItem is null)
            {
                continue;
            }

            playingIds.Add(session.Id);

            if (session.PlayState?.IsPaused == true)
            {
                if (!_pausedSince.TryGetValue(session.Id, out var pausedAt))
                {
                    pausedAt = now;
                    _pausedSince[session.Id] = now;
                }

                if (!config.KeepAwakeWhilePaused
                    || (pausedTimeout > TimeSpan.Zero && now - pausedAt >= pausedTimeout))
                {
                    continue;
                }
            }
            else
            {
                _pausedSince.Remove(session.Id);
            }

            streaming.Add(session);
        }

        foreach (var staleId in _pausedSince.Keys.Where(id => !playingIds.Contains(id)).ToList())
        {
            _pausedSince.Remove(staleId);
        }

        if (streaming.Count > 0)
        {
            _idleSince = null;
            Hold(Describe(streaming), config.PreventSystemSleepOnAcPower);
        }
        else if (_heldAssertions.Count > 0)
        {
            _idleSince ??= now;
            if (now - _idleSince.Value >= releaseDelay)
            {
                ReleaseAll($"no active streams for {releaseDelay.TotalMinutes:0.#} min");
                _idleSince = null;
            }
        }

        UpdateLidClosedMode(config, now);
    }

    // Lid-closed mode follows the assertion (including the release delay), but only when it's enabled
    // and the battery isn't low. A laptop shut in a bag shouldn't run itself flat.
    private void UpdateLidClosedMode(PluginConfiguration config, DateTimeOffset now)
    {
        bool streaming = _heldAssertions.Count > 0;
        bool batteryLow = streaming && config.KeepAwakeWithLidClosed && _sleepControl.IsBatteryLow();
        bool want = streaming && config.KeepAwakeWithLidClosed && !batteryLow;

        if (want == _lidClosedEngaged || now < _lidClosedRetryAfter)
        {
            return;
        }

        var error = _sleepControl.SetSleepDisabled(want);
        if (error is not null)
        {
            _lidClosedRetryAfter = now + LidClosedRetryInterval;
            _logger.LogWarning(
                "Could not turn lid-closed mode {State}: {Error}. {Hint}",
                want ? "on" : "off",
                error,
                LidClosedSetupHint);
            return;
        }

        _lidClosedEngaged = want;
        _lidClosedRetryAfter = DateTimeOffset.MinValue;
        if (want)
        {
            _logger.LogInformation("Lid-closed mode on: the Mac will stay awake with the lid closed");
        }
        else
        {
            var reason = batteryLow ? "battery is low" : !config.KeepAwakeWithLidClosed ? "turned off in settings" : "streaming ended";
            _logger.LogInformation("Lid-closed mode off ({Reason})", reason);
        }
    }

    private void Hold(string name, bool includeSystemSleep)
    {
        if (_heldAssertions.Count > 0 && name == _heldName && includeSystemSleep == _heldIncludesSystemSleep)
        {
            return;
        }

        // Create the new assertions before releasing the old ones so there's never a gap.
        var created = new List<uint>();
        try
        {
            created.Add(MacPowerAssertion.Create(MacPowerAssertion.PreventUserIdleSystemSleep, name));
            if (includeSystemSleep)
            {
                created.Add(MacPowerAssertion.Create(MacPowerAssertion.PreventSystemSleep, name));
            }
        }
        catch
        {
            created.ForEach(TryRelease);
            throw;
        }

        bool wasHolding = _heldAssertions.Count > 0;
        _heldAssertions.ForEach(TryRelease);
        _heldAssertions.Clear();
        _heldAssertions.AddRange(created);
        _heldName = name;
        _heldIncludesSystemSleep = includeSystemSleep;

        if (wasHolding)
        {
            _logger.LogDebug("Updated sleep assertion: {Name}", name);
        }
        else
        {
            _logger.LogInformation("Preventing macOS sleep: {Name}", name);
        }
    }

    private void ReleaseAll(string reason)
    {
        if (_heldAssertions.Count == 0)
        {
            return;
        }

        _heldAssertions.ForEach(TryRelease);
        _heldAssertions.Clear();
        _heldName = null;
        _logger.LogInformation("Allowing macOS sleep again ({Reason})", reason);
    }

    private void TryRelease(uint assertionId)
    {
        try
        {
            MacPowerAssertion.Release(assertionId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not release power assertion {Id}", assertionId);
        }
    }

    // The name shows up in `pmset -g assertions`, so make it say what is keeping the Mac awake.
    private static string Describe(List<SessionInfo> streaming)
    {
        if (streaming.Count == 1)
        {
            var session = streaming[0];
            return $"Jellyfin: streaming \"{ItemTitle(session)}\" to {session.DeviceName ?? session.Client ?? "a client"}";
        }

        var titles = string.Join(", ", streaming.Select(ItemTitle).Distinct());
        return $"Jellyfin: {streaming.Count} active streams ({titles})";
    }

    private static string ItemTitle(SessionInfo session)
    {
        var item = session.NowPlayingItem;
        return string.IsNullOrEmpty(item.SeriesName) ? item.Name : $"{item.SeriesName} - {item.Name}";
    }
}
