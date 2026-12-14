# macOS Keep Awake: a Jellyfin plugin

Stops a Mac running Jellyfin from going to sleep while anyone is streaming from it.

While at least one client is playing something, the plugin holds a macOS power assertion of type
`PreventUserIdleSystemSleep`. That's the same mechanism `caffeinate -i` uses. When the last stream ends
(after a configurable delay), the plugin releases it and the Mac goes back to its normal sleep settings. The display can still sleep.

Assertions belong to the Jellyfin process, so if Jellyfin quits or crashes, macOS drops them right
away. The Mac can't get stuck awake.

## Install

Works with Jellyfin 10.11 or newer on macOS.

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

Dashboard → Plugins → macOS Keep Awake.

| Setting | Default | Meaning |
|---|---|---|
| Keep awake while paused | on | Paused streams keep the Mac awake. |
| Paused timeout (minutes) | 30 | A stream paused longer than this stops counting. `0` = no limit. |
| Stay awake after playback ends (minutes) | 5 | Grace period before the assertion is released. |
| Also block system sleep on AC power | off | Adds a `PreventSystemSleep` assertion (like `caffeinate -s`). macOS honours it only when plugged in. |
| Keep awake with the lid closed | off | While streaming, also stops a MacBook sleeping when its lid closes. Needs one-time setup (see below). |

## Lid-closed mode

A power assertion can't stop a MacBook from sleeping when its lid closes. macOS's system-wide
`SleepDisabled` flag can: `sudo pmset -a disablesleep 1`. With this setting on, the plugin sets that
flag while streaming (following the same release delay) and clears it afterwards.

**One-time setup.** Changing the flag needs root, so run the setup script once in Terminal. It asks for your password.
It's short, so read it before running it:

```sh
curl -fsSLO https://raw.githubusercontent.com/zholmes1/jellyfin-plugin-keepawake/main/setup-lid-closed.sh
less setup-lid-closed.sh
bash setup-lid-closed.sh
```

Then turn on **Keep awake with the lid closed** in the plugin's settings.

It validates the rule with `visudo`, then installs `/etc/sudoers.d/jellyfin-keepawake`. That rule
lets your user run exactly `/usr/bin/pmset -a disablesleep 1` and `… 0` without a password, and
nothing else. To undo it, run `bash setup-lid-closed.sh --remove`. If the rule is missing, the plugin logs a warning
and retries every 10 minutes. Installing the rule later works without restarting Jellyfin.

**Safety.** Unlike an assertion, the flag outlives the process that set it. So:

- The flag is cleared when streaming ends, when Jellyfin shuts down, and again when it starts.
- A small watchdog process (`jellyfin-keepawake-watchdog` in `ps`) clears the flag within about 5 seconds
  if Jellyfin crashes or is force-quit.
- The flag is never set when the battery is below Apple's low-battery warning (about 22%). If the battery drops
  that low mid-stream, the plugin clears the flag, so a closed laptop isn't run flat.

To check: during playback, `pmset -g | grep SleepDisabled` shows `1`. To clear the flag by hand, run `sudo pmset -a disablesleep 0`.

## Checking that it works

Start playing something, then run:

```sh
pmset -g assertions | grep -a Jellyfin
```

You should see something like:

```
pid 3734(jellyfin): [...] PreventUserIdleSystemSleep named: "Jellyfin: streaming "Severance - Pilot" to Living Room TV"
```

The Jellyfin log also gets one line when sleep is blocked and one when it's allowed again.
(`pmset` prints names in MacRoman, so accented titles look garbled there. The display is the only thing affected.)

## Building from source

Requires the .NET SDK 9 or newer (`brew install dotnet`).

```sh
./install.sh      # builds, then copies into ~/Library/Application Support/jellyfin/plugins
```

Then restart Jellyfin. To uninstall a build installed this way, delete the `macOS Keep Awake_*` folder
from the plugins directory and restart.

## Releasing

Bump `<AssemblyVersion>` in the `.csproj` and `changelog` in `meta.json`, commit, then run:

```sh
./release.sh
```

It builds the plugin, zips the DLL with `meta.json`, publishes a GitHub release with the zip,
and adds the version (with its MD5 checksum) to `manifest.json`, the file Jellyfin reads from the repository URL.

## Limitations

- Without lid-closed mode, it only prevents *idle* sleep. Closing a MacBook's lid, choosing
  Apple menu → Sleep, or a low battery will still put the Mac to sleep.
- It only keeps the Mac awake. It can't wake a Mac that's already asleep when a client connects.
  For that, turn on **Wake for network access** in System Settings → Energy (or Battery → Options).

## License

[GPL-3.0](LICENSE)
