# Oriel

Open individual Android apps from your phone in their own sharp PC windows, using
[scrcpy](https://github.com/Genymobile/scrcpy) virtual displays. See [IDEA.md](IDEA.md) for the plan.

*An oriel is a bay window that projects out from a wall. Oriel projects your phone's apps out onto your desktop.*

**Status: Phase 1 started.** A desktop app (`src/`, C# / Avalonia) now sits in front of the logic that the Phase 0
PowerShell scripts proved out. The scripts and their Start menu shortcuts keep working, and they share the app's config.

## Requirements

- Windows, PowerShell 7 (`pwsh`) for the scripts, .NET 10 SDK to build the app
- scrcpy 3.0+ (`winget install Genymobile.scrcpy`)
- Android platform-tools (optional; if present, its adb is used so Android Studio and scrcpy share one adb server.
  Otherwise the adb that ships with scrcpy is used.)
- Phone with Developer options > **Wireless debugging** enabled and paired with this PC once (the app's
  **Set up phone** does the pairing)

## The app

```
dotnet run --project src/Oriel.App
dotnet publish src/Oriel.App -c Release -r win-x64     # single native exe (Native AOT)
installer\build.ps1                                    # artifacts\Oriel-<version>-setup.exe
```

**Installer** (Inno Setup 6.6+, `installer/oriel.iss`): installs per user without an admin prompt (or for all users),
adds a Start menu entry and optionally a desktop one, and offers to install scrcpy with winget on its last page when
it can't find it (if Oriel still says scrcpy is missing, **Check again** finds it without a restart). Upgrades and
the uninstaller ask to close Oriel first. Uninstalling keeps the config and logs.
The version comes from `<Version>` in `src/Oriel.App/Oriel.App.csproj`. The icon's source is
`src/Oriel.App/Assets/oriel.svg`; `make-icon.ps1` next to it rebuilds the `.ico` and the installer images
(needs Inkscape and ImageMagick).

- **Set up phone** (first run): enter the IP, port and code from the phone's *Wireless debugging > Pair device with
  pairing code* and Oriel pairs and connects; no `adb pair` / `adb connect` by hand. If the network hides the phone
  (no mDNS), it asks for the connection port too. **Pair again…** shows when the phone stays unreachable.
- **Phone bar**: connects by itself and reconnects after drops, using the same order as the scripts (below).
  It shows the connection, throttling status, temperatures and battery, and offers to save the phone's new IP
  when it moved. If the phone falls asleep while app windows are open (they turn black), click into a window or
  click **Wake phone**: Oriel wakes the phone and, for windows launched with `turnScreenOff`, keeps its screen dark.
- **Now playing** (in the phone bar): the track, artist, album and app that's playing or paused on the phone, with
  previous / play-pause / next. It reads `dumpsys media_session` every 3 s and sends keys with
  `cmd media_session dispatch`, so it works with any player app. **Mini player** opens the same thing as a
  300 × 64 always-on-top window: drag it anywhere, and it opens there next time.
  **Install media helper on phone** adds album covers and the track length (with a progress bar). It copies a
  10 KB helper to `/data/local/tmp/oriel-media.dex`, which Oriel runs with `app_process` once per track, the way
  scrcpy runs its server, to read them from the player's media session. Nothing is installed as an app, nothing
  goes online, and nothing is pushed until you click it. **Remove media helper** deletes it. The helper's source is
  in `phone-helper/`. `phone-helper/build.ps1` rebuilds the committed dex (it needs a JDK and the Android SDK), so
  building Oriel itself doesn't.
- **Apps**: one row per profile. **Open** starts it (or **Show** brings its window forward), **Edit** changes its
  settings. **Add app…** lists the phone's apps, including the ones Samsung has put to sleep, which
  `scrcpy --list-apps` leaves out. They show under their package name with an *asleep* tag, and still open.
- **Open windows**: each window reconnects and reopens for 15 min after the connection drops. When the last one
  closes and the phone is still locked, the phone goes back to sleep.

Config: `%APPDATA%\Oriel\profiles.json`. On its first run the app copies `config\profiles.json` there, and from then on
the scripts use that copy too. Pass `--config <path>` to use another file. Logs: `%LOCALAPPDATA%\Oriel\logs`.

Tests: `dotnet test` (parsers, including `dumpsys media_session` and the media helper's output, the scrcpy arguments
the scripts build, the connect order against a scripted adb).

## Setup (scripts)

1. Copy `config/profiles.example.json` to `config/profiles.json` and fill in:
   - `device.serial`: `adb shell getprop ro.serialno`
   - `device.ip`: the phone's Wi-Fi IP (best: give it a DHCP reservation on the router)
   - `apps`: one entry per app. Find packages with `scripts\list-apps.ps1 <filter>`
2. `scripts\connect.ps1 -Connect`: checks the connection.
3. `scripts\install-shortcuts.ps1 -Install`: creates Start menu > **Oriel** with one shortcut per app plus **Oriel - Connect** and
   **Oriel - Status** (pin them to the taskbar from there).
   Re-run it after editing the config.

## Scripts

| Script | What it does |
|---|---|
| `launch.ps1 <id> [-ReconnectMinutes 15]` | Connects if needed and opens the app in its own window. If the connection drops mid-session (e.g. you walk away with the phone), keeps reconnecting and reopens the window when the phone is back. |
| `launch.ps1 -Package <pkg> [-Name <title>] [-Display WxH/DPI]` | One-off launch of any installed app without a config entry. Uses the config's `defaults`. |
| `connect.ps1 -Connect` / `-Reset` | Connects and shows which adb connection is used. `-Reset` drops all wireless connections first. |
| `status.ps1 -Once` / `-Watch [-Interval <sec>]` | Throttling status, temperatures (thermal HAL) and battery. `-Watch` polls every 10 s. |
| `list-apps.ps1 <filter>` / `-All` | Installed apps with display names and packages. |
| `install-shortcuts.ps1 -Install [-Desktop]` / `-Remove` | Creates or removes the shortcuts. |

Run any script **without arguments** to see its options. `launch.ps1` also lists the configured apps. `-?` shows
the full help.

Logs: `logs/launcher.log` (connection steps) and `logs/<app-id>.log` (scrcpy output per app).

The scripts read `%APPDATA%\Oriel\profiles.json` once the app has created it, and `config\profiles.json` until then.

## How connecting works

1. `device.ip:port` (fixed port, default 5555). If adb lists it as `offline`, the stale entry is dropped first.
2. mDNS `_adb._tcp` for the phone's serial, in case the IP changed.
3. The wireless debugging (TLS) connection. With `autoTcpip: true` it then runs `adb tcpip 5555` and
   switches to the fixed port. This is what happens after every phone reboot.

The fixed port survives Wi-Fi changes and toggling, but not reboots. Its traffic isn't encrypted (the PC still has
to be authorized on the phone). Set `autoTcpip: false` to stay on wireless debugging only.

## Profile settings

App settings override `defaults`.

| Key | scrcpy flag | Default |
|---|---|---|
| `display` | `--new-display=WxH/DPI` | `720x1000/240` |
| `audio` | (omits `--no-audio`) | `false`, so audio stays on the phone |
| `forceRestart` | `--start-app=+pkg` | `false` |
| `turnScreenOff` | `--turn-screen-off` | `true`: the phone's own screen goes dark but the phone stays awake |
| `keepActive` | `--keep-active` | `true`: simulated activity so the phone never times out mid-session. `false` = wake on demand: the window goes black a few seconds after your last input; click into it to wake the phone (the app does this; scrcpy's Alt+P no longer wakes a dozing phone with scrcpy 5, and right-click sends Back) |
| `noSystemDecorations` | `--no-vd-system-decorations` | `false` |
| `alwaysOnTop` | `--always-on-top` | `false` |
| `imePolicy` | `--display-ime-policy=` | unset (`local` shows the keyboard in the window, `hide` hides it) |
| `videoCodec`, `videoBitRate`, `maxFps` | `--video-codec`, `--video-bit-rate`, `--max-fps` | scrcpy defaults |
| `window` `{x,y,width,height}` | `--window-x/y/width/height` | scrcpy decides |
| `extraArgs` | anything else | `[]` |

DPI: Android lays apps out in `pixels × 160 / dpi` dp. Under 600 dp wide gives the phone layout, 600+ the tablet layout.
`720x1000/240` = 480 × 667 dp.

## Black window = phone asleep

Android stops drawing virtual displays while the phone is **asleep**. Being locked doesn't matter. Findings
(S23 Ultra, Android 17, scrcpy 5.0.1):

- With `--new-display`, scrcpy does **not** wake the phone, so `launch.ps1` wakes it (`KEYCODE_WAKEUP`) first.
- Raising the screen timeout doesn't help: on the lock screen Android uses its own timeout of a few seconds.
  `--keep-active` (simulated user activity) keeps the phone awake, lock screen included.
- `--turn-screen-off` then darkens the phone's panel while the window keeps rendering.
- scrcpy turns the phone screen back on when it exits. When the last window closes and the phone is still
  locked, `launch.ps1` puts it back to sleep.

If you press the phone's power button during a session, the phone really goes to sleep and the windows turn black.
Press it again to wake the phone, then press Alt+O in a scrcpy window to turn the phone's panel off again.

## scrcpy window controls

Right-click = Back, middle-click = Home, Alt+F = 1:1 pixel size, Alt+G = resize to fit. Close the window to end the session.

## License

Oriel is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License
as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.
See [LICENSE](LICENSE).

Oriel uses [scrcpy](https://github.com/Genymobile/scrcpy) (Apache-2.0) and Android's adb, which you install
separately.
