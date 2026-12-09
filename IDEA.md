# Oriel

*An oriel is a bay window that projects out from a wall. Oriel projects your phone's apps out onto your desktop, each in its own window.*

A small native app that opens individual Android apps from your phone in their own sharp, resizable PC windows, using scrcpy. Each app gets its own virtual display on the phone. Think "Phone Link apps, but sharp and configurable", or "WSA, but the apps actually run on your phone".

## Why

- Windows Phone Link can open phone apps in PC windows, but it streams at low resolution and bitrate and has no quality settings. Text-heavy apps (e.g. eksicep) come out blurry, and some don't scroll properly.
- `scrcpy --new-display --start-app=<pkg>` fixes this. The app renders on a virtual display at the resolution and DPI you choose and streams over adb at high quality. Text comes out crystal clear.
- What's left:
  1. scrcpy is a CLI with many flags.
  2. **Wireless adb is annoying to keep connected.** The wireless debugging port changes every time it's toggled. Samsung (and others) turn it off after a reboot or Wi-Fi change. Each time, you find the new port, run `adb connect`, and sometimes pair again. This hurts more day to day than the flags do.

## Why another scrcpy GUI?

Existing GUIs:
- **Escrcpy**: Electron.
- **QtScrcpy**: a reimplementation that lags behind upstream features.
- **guiscrcpy and others**: mostly abandoned.

They all treat the phone as a **device to mirror**.

This project treats it as an **app launcher**. The basic unit is the *app* (a profile), not the device. Each favourite app gets its own window, its own Start menu / taskbar entry, and its own saved size and position. The phone is just where the apps run. As far as I know, no existing tool is built around this, and it's the reason to publish rather than keep a private script.

Second difference: **connecting should need no thought.** Discovery and reconnect come built in. They aren't a "later" item.

## Phase 0: test on myself first (before writing the app)

- PowerShell script plus one Windows shortcut per app, all calling scrcpy with fixed flags.
- A small reconnect script built on `adb mdns services`.
- Use it daily for about 2 weeks. Whatever the scripts end up needing (app list, reconnect edge cases, window placement) becomes the real v1 spec.
- **Started 2026-12-01**: see `scripts/` and README.md. Findings so far:
  - `scrcpy --list-apps` **leaves out apps Samsung has put to sleep** (`enabled=4`, "disabled until used", e.g. eksicep), but `--start-app=<package>` still launches them. The app picker can't rely on `--list-apps` alone. Fall back to `pm list packages` plus a launcher-activity lookup (`cmd package resolve-activity`).
  - `conhost.exe --headless pwsh …` runs shortcuts without a console window on Windows 11.
  - **Black window = phone asleep** (locked is fine). With `--new-display` scrcpy does not wake the phone, and
    raising `screen_off_timeout` doesn't help because the lock screen has its own few-second timeout. What works:
    `KEYCODE_WAKEUP` before launch, plus `--keep-active --turn-screen-off`. The app must own this
    (wake on launch, sleep again after the last session if the phone is still locked) and explain the power-button case.
  - **Load** (Apple Music playing, one 450x900/150 window; % of one phone core, 800% = all 8 cores):
    PC side ~0% CPU, 63 MB RAM, near-zero network for a static screen. With the window open vs. closed (phone asleep):
    systemui 28→2, surfaceflinger 14→0, media.hwcodec 17→0, Samsung camera provider 16→0 (probably face
    unlock on the "awake" lock screen; unverified), scrcpy server 6→0, Apple Music 16→10. That's roughly 85% of one core
    (~10% of the phone), and most of it is the cost of keeping the phone awake, not the video stream. Battery
    readings were too noisy to compare (−300…−610 mA open, −450 mA closed). Unrelated: the Phone Link companion
    (`com.microsoft.appmanager`) used 77–93% of a core the whole time.
  - **Gaming** (Doomsday: Last Survivors, Unity, 1600x900/320 landscape, default H.264 8 Mbit/s, 4 min of play):
    the stream ran at a steady 30 FPS, which looks like the game's own cap. The user found it smooth with no
    noticeable lag. PC: scrcpy 0.2–0.3% CPU (hardware decode), 10–18 Mbit/s on the network. Phone: no throttling,
    CPU ~50 °C, GPU 54–69 °C, battery draw 1.0–1.9 A, but the surface was still warming (32.7 → 38.5 °C, ~1 °C/min
    at the end), so long sessions need a longer test.
    With the game's 60 FPS setting on: 57–61 FPS (brief dips to ~50), "much smoother" according to the user. Game CPU
    80–144% of a core, light throttling (level 1) throughout. The phone started warm, and its surface levelled off at ~41.8 °C.
    The network sat flat at the 8 Mbit/s default, so at 60 FPS the stream is bitrate-limited. Gaming profiles may want
    `--video-bit-rate=16M` and/or H.265. The PC stayed under 1% CPU.
  - Reconnect test (left Wi-Fi range for 6 min): adb noticed the drop after ~20 s and removed the device after ~45 s.
    mDNS kept stale entries for ~2 min. On return, adb reconnected the wireless debugging connection by itself
    within 10 s, on a **new port**. Port 5555 was still being announced but needed an explicit `adb connect`.
  - Default display `720x1000/240` (480×667 dp, phone layout) fits a 1080p monitor.
  - Wireless adb stability (week 1): no drops while streaming music or gaming. The phone gets hot while gaming.
  - Sleeping apps are the norm, not an edge case: **66 of 145** third-party apps on the S23 were `enabled=4`
    (ChatGPT, Bitwarden, Teams...). `pm list packages -3 -d` lists them in one call. Their labels can't be read
    over the shell (no aapt on the phone), so the app picker shows them by package name. Launching one wakes it,
    and from then on `--list-apps` shows its real name. A helper APK could supply the labels later.

## Phase 1: the app (started 2026-12-08)

`src/Oriel.Core` (logic, no UI), `src/Oriel.App` (Avalonia), `tests/Oriel.Core.Tests`. Core is a straight port of
`scripts/Common.ps1` + `launch.ps1`: same connect order, same scrcpy arguments (tested against `launcher.log`).
The config moved to `%APPDATA%\Oriel\profiles.json`, and the scripts follow it, so shortcuts and app share one config.

Done in the first slice: background connect/reconnect with a 10 s health poll (thermal status, temperatures, battery,
wakefulness), the IP-changed hint, app picker (incl. sleeping apps), profile editor, session list (reconnect for
15 min after drops, sleep the phone after the last window if locked), a "Wake phone" button while windows are black,
and quit confirmation while windows are open.

Not yet: tray, shortcuts pointing at the app, QR pairing, window position memory,
`adb tcpip` as an explicit opt-in toggle (still the scripts' `autoTcpip`), bundled scrcpy/adb.

Done since: app icon (a lit oriel window) and an Inno Setup installer (`installer/`), per user by default; scrcpy is
not bundled but offered through winget when missing. Pairing with a code from the app (IP, port, code; the
connection port only when mDNS doesn't find the phone), and "Check again" for scrcpy: a winget install without
Developer Mode adds scrcpy's folder to PATH instead of a link, which processes started earlier don't see, so the
locator also reads PATH from the registry and searches winget's package folder.
Single instance: starting Oriel again brings the running window to the front (named mutex `Oriel.Running`, which
is also the installer's AppMutex, plus an `Oriel.Activate` event).
Waking for wake-on-demand windows (2026-12-09, scrcpy 5.0.1, Android 17): scrcpy's Alt+P no longer wakes a dozing
phone, and with `--new-display` scrcpy never turns the panel off again after a power key anyway. The virtual display
shares the phone's power group (Android ignores scrcpy's FLAG_OWN_DISPLAY_GROUP), so any wake lights the panel. The app
now wakes it itself, when you click into a session window (WinEvent mouse capture with the pointer in the client area;
not on foreground changes, which every virtual desktop switch causes, nor on title bar drags) and from "Wake phone": `KEYCODE_WAKEUP`, then `cmd display power-off 0` half a second later for `turnScreenOff` sessions (run
straight after the wake, the panel stays on). The panel flashes for about half a second; the phone dozes again ~5 s after
the last input, as before.

## Core features (v1)

- **Device picker**: list connected devices (USB and wireless) with model, serial and status, and live connect/disconnect events.
- **Wireless connect that just works**:
  - Find devices via mDNS (`_adb-tls-connect._tcp`), so the user never types a port.
  - **QR-code pairing**: the PC shows the QR and the phone scans it from "Pair device with QR code". Format: `WIFI:T:ADB;S:<name>;P:<password>;;`, found via `_adb-tls-pairing._tcp`. Pairing code as a fallback.
  - Remember paired devices. Reconnect automatically when one appears on the network.
- **App picker**: list installed apps with display names (`scrcpy --list-apps`), searchable.
- **Profiles**: saved settings per app:
  - virtual display size and DPI (`--new-display=WxH/DPI`)
  - audio off by default (`--no-audio`), so audio keeps going from the phone to the BT headphones
  - force-restart the app on launch (`--start-app=+pkg`)
  - hide system decorations (`--no-vd-system-decorations`)
  - bitrate/codec, window title, always-on-top
  - a free-form extra-arguments field for anything the UI doesn't expose
- **Launch / session list**: start profiles, see running sessions, close them.
- **Shell integration**: export a profile as a Windows shortcut or jump list entry (`launcher.exe --profile <id>`).
  - Needs a **single-instance + IPC** design. A shortcut started while the launcher is running hands the launch to the existing instance, so the session shows up in its list. If the launcher isn't running, it starts headless or in the tray.

## Connection reliability (the actual hard part)

Wireless adb drops even in Android Studio, and "remove device and re-add" sometimes doesn't fix it. adb's reliability sets the ceiling, so the launcher has to detect drops and recover from them itself.

**Why connections drop** (most to least common, to confirm during Phase 0):
1. Wireless debugging gets switched **off on the phone** after a Wi-Fi change or reboot. Nothing on the PC can fix that without the helper app or `tcpip` mode (below).
2. **A dead connection stays in adb.** After the phone's Wi-Fi sleeps, the device sits as `offline`, and the stale entry blocks a fresh connect for the same serial. This is likely why "remove and re-add" fails. `adb disconnect <serial>` (and, as a last resort, `adb kill-server`) clears it.
3. **mDNS gets lost.** Routers and mesh systems often drop or rate-limit multicast. If the announcement is missed, auto-connect never fires.
4. **Two adb versions fighting** (see Gotchas).
5. The port changes after every toggle, so remembering `ip:port` doesn't work.

**Recovery loop (per device):**
- Online: run a cheap shell command every 10–15 s. It detects drops fast and doubles as the thermal poll. Test whether it also stops the phone's Wi-Fi from going idle.
- Offline or missing: `adb disconnect <serial>`, then look in `adb mdns services`, then `adb connect ip:port`. If tcpip mode is enabled, try `ip:5555`.
- If there's still no mDNS service, wireless debugging is off on the phone. Show the user a clear message, a re-pair QR, or (later) let the helper app switch it back on.
- `adb kill-server` only after asking, because it also kills Android Studio's sessions.
- **Restart the scrcpy sessions** that died with the connection once the device is back. Profiles make this cheap, and it's a feature no other GUI has.

**Optional "stable mode": `adb tcpip 5555`.** Once connected, this switches the phone's adb to a fixed port 5555. That survives Wi-Fi changes and toggling, and reconnecting is just `adb connect <ip>:5555`, with no mDNS. Downsides: lost on reboot, needs a DHCP reservation for the phone, and traffic isn't encrypted (RSA authorization is still required). Offer it as an opt-in toggle with a clear explanation.
- Tested on the S23 Ultra (2026-12-01): after `adb tcpip 5555`, the phone **also advertises `_adb._tcp` at `<ip>:5555` over mDNS**, and the TLS connection stays up. So the IP can be found over mDNS too, and the DHCP reservation is just a backup.
- adb then lists **the same phone twice** (the TLS entry and `ip:5555`). The launcher must merge them by the hardware serial (`getprop ro.serialno`) and always pass `-s`. Plain `scrcpy` fails with "more than one device".
- scrcpy's own `--tcpip=<ip>:5555` connects (and reconnects) before starting. Handy for the Phase 0 shortcuts.

## Per-app power mode (from Phase 0)

- **Always on** (`--keep-active --turn-screen-off`): always live, but costs ~10% phone CPU because the invisible lock screen keeps drawing. For reading apps.
- **Wake on demand** (no `--keep-active`): the phone sleeps a few seconds after the last input and the window goes black. Free when idle. For remote-control apps like Apple Music.
  - Verified 2026-12-01 (Apple Music): after a wake with no input, the phone slept again in ~8 s (lock screen timeout). While scrolling and clicking in the window it stayed awake (32 s test), then slept a few seconds after the input stopped. **Input in the window counts as user activity.**
  - The launcher polls the phone's power state (it already polls for the thermal badge) and shows a **"Phone asleep — click to wake" overlay** on top of the black window. It's a small borderless window owned by the launcher that follows the scrcpy window's position and size.
  - Clicking it sends `KEYCODE_WAKEUP`, which never toggles, unlike scrcpy's Alt+P (a power-button press that also puts the phone to sleep if it's awake). Right-click is unusable for waking: scrcpy sends Back, which closes the app on the virtual display.
  - scrcpy's own window can't be drawn into without forking scrcpy. Its title *can* be changed from outside (`SetWindowText`), a cheap Phase 0 stand-in.

## Later

- Tray icon with a quick-launch menu of favourite profiles.
- Global hotkeys per profile.
- Remember window position per profile. scrcpy takes `--window-x/y/width/height` but doesn't report where the window ended up. The launcher would read it from the SDL window (by PID, via `GetWindowRect`) before the session closes.
- **Optional Android helper app**: a tiny APK given `WRITE_SECURE_SETTINGS` once over adb, which turns wireless debugging back on (`adb_wifi_enabled`) when the phone joins a trusted Wi-Fi network. This is the same trick Shizuku, LADB and Tasker setups use. It removes the last manual step, at the cost of a second codebase.
- **Device health badge**: poll every 5–10 s over the existing adb connection.
  - `dumpsys thermalservice` gives the thermal status: 0 none, 1 light, 2 moderate, 3 severe, 4 critical, 5 emergency, 6 shutdown. It also lists per-sensor temperatures (CPU/GPU/battery/skin) from the thermal HAL.
  - `dumpsys battery` gives the battery temperature (in tenths of °C), level and charging state.
  - Warn at status ≥ moderate, because that's when the encoder throttles and streams start to lag. Optionally offer "restart session at lower res/bitrate", since scrcpy can't change those mid-session.
  - Sensor coverage varies by device. **Checked on the S23 Ultra (One UI, 2026-12-01):**
    - The thermal HAL 2.0 lists AP (SoC), PA (modem power amplifier), BAT, MAINBATRAW, SKIN and USB. SUBBAT reads 0.0 on single-battery phones, so ignore it.
    - `dumpsys battery` also gives `current now` (mA, negative while discharging). It's long on Samsung: parse only the lines you need.
    - `/sys/class/thermal/thermal_zone*/{type,temp}` **is readable** without root: 85 of 95 zones, with per-core CPU and GPU readings in millidegrees °C. Good for a detail view. Use the HAL status for warnings.
    - Parse `Temperature{mValue=…, mType=…, mName=…, mStatus=…}` from the "Current temperatures from HAL" section.
- Screenshot / record buttons (`--record`).
- Linux/macOS builds. Avalonia makes these cheap, but the Windows shell integration (shortcuts, jump lists, Job Objects) needs equivalents.

## Tech stack

- **C# / .NET + Avalonia**: the app only starts processes and parses text, so there's no need for C++/ImGui or Rust/Tauri. scrcpy's own SDL window does the video rendering.
- **Native AOT** for a single small exe that starts fast. Needs compiled bindings and System.Text.Json source generators. **Verify that AdvancedSharpAdbClient works with trimming/AOT early.** If it doesn't, fall back to calling the `adb` CLI.
- **AdvancedSharpAdbClient**: talk to the adb server directly (device list, events, shell) instead of parsing `adb` output.
  - Phase 1 decision: **not yet.** The app calls the `adb` CLI like the scripts do. It's AOT-safe and already proven.
    Revisit when device events (`track-devices`) are worth it.
- **Bundling adb**: scrcpy's Windows release already ships `adb.exe` (+ `AdbWinApi.dll`, `AdbWinUsbApi.dll`), so bundling
  scrcpy brings adb along. The app looks for it next to `scrcpy.exe` after the SDK and PATH. Before a public
  release, check the redistribution terms of Google's prebuilt platform-tools (scrcpy and Escrcpy ship them; adb's
  source is Apache-2.0).
- **mDNS**: use adb's own `adb mdns services` first. Only add a .NET mDNS library if that proves unreliable.
  - Recent adb servers **connect to already-paired devices automatically** over mDNS. The serial then looks like `adb-<serial>-<id>._adb-tls-connect._tcp`. Reconnect may mostly mean "keep the adb server running and watch device events", plus a fallback `adb connect` when auto-connect misses. Test how reliable this is on Samsung during Phase 0.
- **scrcpy** runs as a child process with a built argument list.
- **Windows Job Object** so scrcpy child processes close when the launcher does. Decide whether sessions should survive "close to tray". Probably yes, so the job only matters when the launcher exits.
- Profiles stored as JSON in `%APPDATA%`.

## Gotchas / notes

- **Pin and bundle a known scrcpy version.** scrcpy's flags change between releases. Check the version at startup.
- **Use one adb.** If Android SDK platform-tools is installed, use *that* adb for everything, and point scrcpy at it with the `ADB` environment variable. Use the bundled adb only when no SDK is found. Android Studio and scrcpy each start a server on port 5037, and when their adb versions differ they keep killing each other's server. That looks exactly like "random disconnects". (Dev machine on 2026-12-01: SDK and scrcpy-winget adb were both 37.0.1, so fine for now, but they update independently.)
- scrcpy forwards audio and *takes over* the phone's playback on Android 11+ by default, which is why profiles default to `--no-audio`.
- Pairing is one-time per PC. Connecting has to happen again after every toggle, reboot or network change, which is why reconnect is in v1.
- **Black windows**: apps that block screen capture (banking, DRM video, some messengers) show black on a virtual display. Detect it or document it, because users will report it as a launcher bug.
- Some apps ignore the mouse wheel (touch-only scrolling). The launcher can't fix that, but click-and-drag works.
- Text input on virtual displays: check where the on-screen keyboard appears (`--display-ime-policy` in recent scrcpy) and use the PC keyboard where possible.
- Several sessions at once means several encoders running on the phone. Watch battery and heat.
- `--new-display` / `--start-app` need scrcpy 3.0+ and a reasonably recent Android (virtual displays: Android 10+, launching apps on them works best on 11+).
- **Licensing**: Oriel is GPL-3.0-or-later. scrcpy is Apache-2.0, which can be combined with GPL-3.0. Bundling scrcpy (and the adb it ships with) means including its license and notices.

## Effort estimate

- Phase 0 (scripts): an evening.
- MVP (device picker, app picker, profiles, launch, mDNS reconnect): **1–2 weekends**. Launching alone is a few hundred lines. Reliable wireless reconnect and the single-instance/shortcut handling are where the time goes.
- QR pairing, tray, hotkeys, window memory: a few more evenings each.
- Android helper app: a separate small project. Do it only if the reconnect pain is still there after v1.
