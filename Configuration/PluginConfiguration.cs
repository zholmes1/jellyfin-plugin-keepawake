using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.KeepAwake.Configuration;

/// <summary>
/// User-editable settings, persisted by Jellyfin as XML in plugins/configurations.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets a value indicating whether a paused stream still keeps the Mac awake.</summary>
    public bool KeepAwakeWhilePaused { get; set; } = true;

    /// <summary>Gets or sets how long a paused stream keeps the Mac awake, in minutes. 0 = no limit.</summary>
    public int PausedTimeoutMinutes { get; set; } = 30;

    /// <summary>
    /// Gets or sets how long to stay awake after the last stream ends, in minutes, so the Mac doesn't
    /// fall asleep between episodes or while someone picks the next thing to watch.
    /// </summary>
    public int ReleaseDelayMinutes { get; set; } = 5;

    /// <summary>
    /// Gets or sets a value indicating whether to also take a PreventSystemSleep assertion
    /// (like <c>caffeinate -s</c>), which macOS honours only on AC power.
    /// </summary>
    public bool PreventSystemSleepOnAcPower { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to also set <c>pmset disablesleep 1</c> while streaming, so
    /// closing a MacBook's lid doesn't sleep it. Needs the one-time sudo rule from setup-lid-closed.sh.
    /// It switches off automatically when the battery is low.
    /// </summary>
    public bool KeepAwakeWithLidClosed { get; set; }
}
