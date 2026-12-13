using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Jellyfin.Plugin.KeepAwake;

/// <summary>
/// Controls macOS's system-wide <c>SleepDisabled</c> flag (<c>pmset disablesleep</c>), which unlike a
/// power assertion also stops the Mac sleeping when the lid closes.
/// </summary>
internal interface ISleepControl : IDisposable
{
    /// <summary>Sets the flag. Returns null on success, otherwise an error message.</summary>
    string? SetSleepDisabled(bool disabled);

    /// <summary>Gets a value indicating whether the Mac is on battery and below Apple's low-battery warning (about 22%).</summary>
    bool IsBatteryLow();
}

/// <summary>
/// Sets the flag through <c>sudo -n /usr/bin/pmset -a disablesleep 0|1</c>. The sudoers rule
/// installed by setup-lid-closed.sh allows exactly those two commands without a password.
/// </summary>
internal sealed partial class PmsetSleepControl : ISleepControl
{
    private const string IOKitLib = "/System/Library/Frameworks/IOKit.framework/IOKit";
    private const int IOPSLowBatteryWarningEarly = 2;
    private const int IOPSLowBatteryWarningFinal = 3;
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(10);

    // Unlike a power assertion, SleepDisabled survives the process that set it. If Jellyfin crashes or is
    // force-quit, this watchdog clears the flag within about 5 seconds. It ignores HUP/INT/TERM so it
    // survives a process-group kill. Dispose() SIGKILLs it on a normal shutdown.
    private const string WatchdogScript =
        "trap '' HUP INT TERM; exec >/dev/null 2>&1; "
        + "while /bin/kill -0 \"$1\"; do /bin/sleep 5; done; "
        + "/usr/bin/sudo -n /usr/bin/pmset -a disablesleep 0";

    private Process? _watchdog;

    /// <inheritdoc />
    public string? SetSleepDisabled(bool disabled)
    {
        if (disabled)
        {
            // Start the watchdog first so there's never a moment where the flag is set without it.
            EnsureWatchdog();
        }

        var psi = new ProcessStartInfo("/usr/bin/sudo")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-n", "/usr/bin/pmset", "-a", "disablesleep", disabled ? "1" : "0" })
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi);
        if (process is null)
        {
            return "could not start sudo";
        }

        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(CommandTimeout))
        {
            process.Kill();
            return "sudo pmset timed out";
        }

        if (process.ExitCode == 0)
        {
            return null;
        }

        var message = (stderr.Result + " " + stdout.Result).Trim();
        return string.IsNullOrEmpty(message) ? $"sudo pmset exited with code {process.ExitCode}" : message;
    }

    /// <inheritdoc />
    public bool IsBatteryLow() => IOPSGetBatteryWarningLevel() is IOPSLowBatteryWarningEarly or IOPSLowBatteryWarningFinal;

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            if (_watchdog is { HasExited: false })
            {
                _watchdog.Kill();
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }

        _watchdog?.Dispose();
        _watchdog = null;
    }

    private void EnsureWatchdog()
    {
        if (_watchdog is { HasExited: false })
        {
            return;
        }

        _watchdog?.Dispose();
        var psi = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(WatchdogScript);
        psi.ArgumentList.Add("jellyfin-keepawake-watchdog"); // $0, so it's easy to spot in ps
        psi.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _watchdog = Process.Start(psi);
    }

    // IOPSLowBatteryWarningLevel IOPSGetBatteryWarningLevel(void);
    // 1 = none (or on AC power), 2 = early (below ~22%), 3 = final (about 10 minutes left).
    [LibraryImport(IOKitLib)]
    private static partial int IOPSGetBatteryWarningLevel();
}
