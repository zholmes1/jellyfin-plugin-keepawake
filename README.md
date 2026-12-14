# macOS Keep Awake: a Jellyfin plugin

Stops a Mac running Jellyfin from going to sleep while anyone is streaming from it.

- **Idle sleep:** while at least one client is playing something, the plugin holds a macOS power
  assertion (`PreventUserIdleSystemSleep`, the same mechanism `caffeinate -i` uses). When the last
  stream ends, after a configurable delay, it lets go, and the Mac goes back to its normal sleep settings.
  The display can still sleep. Assertions belong to the Jellyfin process, so if Jellyfin quits or
  crashes, macOS drops them right away.
- **Lid-closed mode (optional):** on a MacBook, it can also keep the Mac awake with the lid closed
  while streaming. See [Lid-closed mode](#lid-closed-mode).

Built for Jellyfin 10.11 on macOS (tested on 10.11.5, Apple Silicon).

## Install

1. In Jellyfin, go to **Dashboard → Plugins → Manage Repositories** and add a repository with this URL:

   ```
   https://raw.githubusercontent.com/zholmes1/jellyfin-plugin-keepawake/main/manifest.json
   ```

2. Find **macOS Keep Awake** in the plugin catalog (category *General*) and install it.
3. Restart Jellyfin (quit and reopen Jellyfin.app).

New versions then appear in the catalog as updates.

## How it decides "streaming"

- Any session with something playing counts (video, music, Live TV). It doesn't matter whether the
  stream is direct-played or transcoded, or whether the client is local or remote.
- Playback start/stop/progress events take effect immediately. A 15-second poll is the backstop.
- **Paused** streams count for 30 minutes by default, then stop counting until playback resumes.
- After the last stream ends, the Mac stays awake **5 more minutes** by default. That covers autoplay
  gaps between episodes and the time it takes to pick the next thing.

## Settings

Dashboard → Plugins → macOS Keep Awake. Changes take effect within 15 seconds, without a restart.

| Setting | Default | Meaning |
|---|---|---|
| Keep awake while paused | on | Paused streams keep the Mac awake. |
| Paused timeout (minutes) | 30 | A stream paused longer than this stops counting. `0` = no limit. |
| Stay awake after playback ends (minutes) | 5 | Grace period before the Mac is allowed to sleep. |
| Also block system sleep on AC power | off | Adds a `PreventSystemSleep` assertion (like `caffeinate -s`). macOS honours it only when plugged in. |
| Keep awake with the lid closed | off | While streaming, also stops a MacBook sleeping when its lid closes. Needs one-time setup (below). |

## Lid-closed mode

A power assertion can't stop a MacBook from sleeping when its lid closes. macOS's system-wide
`SleepDisabled` flag can: `sudo pmset -a disablesleep 1`. With this setting on, the plugin sets that
flag while streaming (following the same release delay) and clears it afterwards.

### One-time setup

Changing the flag needs root, so run the setup script once in Terminal. It asks for your password.
It's short, so read it before running it:

```sh
curl -fsSLO https://raw.githubusercontent.com/zholmes1/jellyfin-plugin-keepawake/main/setup-lid-closed.sh
less setup-lid-closed.sh
bash setup-lid-closed.sh
```

The script validates a sudoers rule with `visudo`, then installs it as `/etc/sudoers.d/jellyfin-keepawake`.
The rule lets your user run exactly `/usr/bin/pmset -a disablesleep 1` and `… 0` without a password, and
nothing else. Finally it switches the flag on and off once, to check that the rule works on your macOS.
If Jellyfin runs as a different user, use `JELLYFIN_USER=<name> bash setup-lid-closed.sh`.

Then turn on **Keep awake with the lid closed** in the plugin's settings. If the rule is missing, the plugin
logs a warning and retries every 10 minutes. Installing the rule later works without restarting Jellyfin.

### Safety

Unlike an assertion, the flag outlives the process that set it. So:

- The flag is cleared when streaming ends, when Jellyfin shuts down, and again when it starts.
- A small watchdog process (`jellyfin-keepawake-watchdog` in `ps`) clears the flag within about 5 seconds
  if Jellyfin crashes or is force-quit.
- The flag is never set when the battery is below Apple's low-battery warning (about 22%). If the battery drops
  that low mid-stream, the plugin clears the flag, so a closed laptop isn't run flat.

## Checking that it works

Start playing something, then run:

```sh
pmset -g assertions | grep -a Jellyfin
```

You should see something like:

```
pid 3734(jellyfin): [...] PreventUserIdleSystemSleep named: "Jellyfin: streaming "Severance - Pilot" to Living Room TV"
```

With lid-closed mode on, `pmset -g | grep SleepDisabled` shows `1` during playback.

The Jellyfin log records each change: `Preventing macOS sleep: …`, `Lid-closed mode on`,
`Lid-closed mode off (…)`, and `Allowing macOS sleep again (…)`.
(`pmset` prints names in MacRoman, so accented titles look garbled there. The display is the only thing affected.)

## Troubleshooting

| Symptom | Fix |
|---|---|
| Log says `Lid-closed mode won't work` or `Could not turn lid-closed mode on`, with `a password is required` | Run the [one-time setup](#one-time-setup), or turn the setting off. |
| The Mac still sleeps when the lid closes | Check that **Keep awake with the lid closed** is on and the battery is above about 22%. |
| Nothing shows up in `pmset -g assertions` during playback | Check the log for `macOS Keep Awake started`. If it's missing, the plugin didn't load; check the plugin's status under Dashboard → Plugins. |
| `SleepDisabled` stuck at `1` after Jellyfin is gone | `sudo pmset -a disablesleep 0` (normally the watchdog does this). |
| Plugin missing from the catalog | The catalog only lists it on Jellyfin 10.11 or newer. |

## Uninstall

1. Dashboard → Plugins → **macOS Keep Awake** → Uninstall, then restart Jellyfin.
2. If you did the lid-closed setup, remove the sudo rule: `bash setup-lid-closed.sh --remove`.

## Limitations

- Without lid-closed mode, it only prevents *idle* sleep. Closing a MacBook's lid, choosing
  Apple menu → Sleep, or a low battery will still put the Mac to sleep.
- It only keeps the Mac awake. It can't wake a Mac that's already asleep when a client connects.
  For that, turn on **Wake for network access** in System Settings → Energy (or Battery → Options).

## Development

| File | What it does |
|---|---|
| `KeepAwakeService.cs` | Watches sessions; decides when to hold the assertion and when to use lid-closed mode. |
| `MacPowerAssertion.cs` | IOKit interop for power assertions. |
| `LidClosedSleepControl.cs` | `sudo pmset disablesleep`, the crash watchdog, and the battery check. |
| `Plugin.cs`, `PluginServiceRegistrator.cs` | Plugin entry point and service registration. |
| `Configuration/` | Settings model and the dashboard settings page. |
| `manifest.json` | The plugin repository Jellyfin reads. Written by `release.sh`; don't edit by hand. |

### Building from source

Requires the .NET SDK 9 or newer (`brew install dotnet`).

```sh
./install.sh      # builds, then copies into ~/Library/Application Support/jellyfin/plugins
```

Then restart Jellyfin.

### Releasing

Requires the .NET SDK, `jq`, and the GitHub CLI (`gh`) signed in to an account that can push to this repo.

1. Bump `<AssemblyVersion>` in `Jellyfin.Plugin.KeepAwake.csproj` and `changelog` in `meta.json`.
2. Commit and push to `main`.
3. Run `./release.sh`.

The script refuses to run on a dirty tree, an unpushed `main`, or a version that's already released. It builds the plugin,
zips the DLL with `meta.json`, tags the commit, and publishes a GitHub release with the zip. Then it downloads the
zip back to check its MD5 and adds the version to `manifest.json`. Servers that have added the repository see
the update the next time they refresh the catalog.

## License

[GPL-3.0](LICENSE)
