# CamPane

![CamPane banner: a phone with its camera lens facing the viewer, next to a PC window showing the picture](docs/hero.png)

Software that shows the camera of an Android device in a single window on a Windows PC (work in progress).

English | [日本語](README.md)

> [!IMPORTANT]
> **Work in progress.** v0.1.1 is the first release that contains the app itself (PC and device). The unreleased v0.1.0 ran on the author's PC and a dtab d-01J (Android 7.0): the device's camera appeared in the window on the PC. v0.1.1 fixes the connection code on top of that, and the fixed version has only been checked by automated tests and on an Android 7.0 emulator.
>
> **Whether Discord screen share or a recorder can capture this window has not been checked yet.**

## Contents

- [Screenshots](#screenshots)
- [What it does](#what-it-does)
- [Current status](#current-status)
- [Installing](#installing)
- [Using it](#using-it)
- [Safety and privacy](#safety-and-privacy)
- [What the measurements showed](#what-the-measurements-showed)
- [Measurement tools (probes)](#measurement-tools-probes)
- [Building from source](#building-from-source)
- [Documents](#documents)
- [License](#license)

## Screenshots

| PC: video window | PC: main |
|---|---|
| ![A window showing a desk. At the bottom, a bar with buttons for always on top, mirror, rotate, frame, snapshot, diagnostics and stop](docs/images/pc-video.en.png) | ![The state "Showing video" with the device name, buttons to stop the video and to disconnect, the list of paired devices, and an Add device button](docs/images/pc-main.en.png) |

| Device: home | Device: while showing |
|---|---|
| ![The name of the paired PC and a large Show button](docs/images/tablet-home.en.png) | ![The camera picture with a "Sending" band that names the PC. Below it, buttons for stop, size and frame rate](docs/images/tablet-cast.en.png) |

All names and pictures shown are samples.

## What it does

A way to use an Android device on your desk as a camera, to show your hands (fingers on an instrument, a sketch on paper, a board game) in a call or a screen share.

The device compresses its camera video to H.264 and sends it to the PC over TLS. The PC side just shows it in an ordinary window; the idea is that you pick that window in Discord screen share or a recorder. It does not install a virtual camera (no driver). No audio.

```mermaid
flowchart LR
    cam["Device camera"] --> enc["Compress to H.264<br/>(device encoder)"]
    enc --> tls["Send over TLS<br/>(USB or LAN)"]
    tls --> dec["Decode H.264<br/>(Media Foundation on the PC)"]
    dec --> win["One window on the PC"]
    win --> share["Pick it in Discord screen share<br/>or a recorder"]
```

| Where | What you can do |
|---|---|
| Device: home | **Show** opens the camera and starts sending. Add a PC, settings |
| Device: while showing | A band that says "Sending" and names the PC. Stop, switch camera, light (only on devices that have one), size (1920x1080, 1280x720 or 640x480, whichever the device supports), frame rate (15 or 30), diagnostics |
| PC: video window | Shows the video at its own aspect ratio. Always on top, mirror, rotate 90 degrees right, hide the frame, take a snapshot (PNG), diagnostics |
| PC: main | State, connected device, stop video, disconnect, add a device, unpair |
| PC: settings | USB, LAN, port, adb location, keep the last picture after disconnecting, snapshot folder, start with Windows, language (Japanese or English) |
| PC: tray | Shows the state by the shape and color of the icon. Open, stop video, exit. Closing the main window puts it in the tray |

Because it handles a camera, the app keeps to these rules:

- While the camera is running, the device always shows "Sending" and the name of the PC it sends to.
- It only streams while the app is on screen. Sending it to the background or turning the screen off stops the camera.
- Only the Show button on the device can open the camera. The PC has no command to make the device open its camera.
- Closing the video window on the PC stops the device's camera too.
- Video is never stored. The only thing saved is the single picture you take with the snapshot button on the PC. No audio, and no microphone permission.
- Only paired devices get through. Nothing is sent to the internet.

## Current status

The latest version is [v0.1.1](https://github.com/takosasi-dev/cam-pane/releases/tag/v0.1.1) (pre-release).

There are three levels of checking. "Emulator" means an Android 7.0 emulator connected to a windowless test receiver on the PC that is built from the same connection code as the app. "Real hardware" means the author's PC and a dtab d-01J (Android 7.0), and **what ran there was v0.1.0, before the fixes.**

| Feature | Automated tests | Emulator (v0.1.1) | Real hardware (v0.1.0) |
|---|---|---|---|
| Pairing and connecting over USB | Done | Done | Done |
| Show puts the video on the PC | Done | Done (up to reaching the PC) | Done (1280x720, 29 fps) |
| Stop video on the PC stops the device's camera | Done | Done | Done |
| Going to the background closes the camera | Done | — | Done (with the windowless receiver) |
| Switching cameras | — | — | Done (about 2.5 s, with the windowless receiver) |
| Showing again after a drop (the PC freezes, only the device side drops, the device-side port disappears) | Done | Done | **Not yet** |
| Connecting over LAN | Done (within one PC) | Only with a manually entered address | **Not yet** |
| Mirror, rotate and snapshot in the video window | Done (drawn off screen) | — | **Not yet** |
| Always on top, hide the frame | — | — | **Not yet** |
| Orientation of the front camera | — | — | **Not yet** |
| Capturing the window in Discord screen share or a recorder | — | — | **Not yet** |
| Comparison with existing products for the same purpose | — | — | Not started |

## Installing

### What you need

| Item | Notes |
|---|---|
| A Windows 11 (x64) PC | No administrator rights needed |
| A device with Android 7.0 or later | It needs a camera |
| adb (Android SDK Platform-Tools) | Used for the USB connection. Run `winget install Google.PlatformTools` in PowerShell, then reopen PowerShell |

Turn on USB debugging on the device.

1. On the device, open Settings → About, and tap the build number 7 times (this shows the developer options).
2. Open Developer options and turn on USB debugging.
3. Connect the device to the PC by USB and tap Allow when the device asks whether to allow USB debugging.

Where these settings live depends on the device.

### Install

1. Download `CamPane-v0.1.1-win-x64.zip` from the [v0.1.1 release](https://github.com/takosasi-dev/cam-pane/releases/tag/v0.1.1) and extract it to a folder you will not move later (the firewall permission and "Start with Windows" are tied to the location of the exe). `CamPane.App.exe` is the app. It bundles the .NET 10 runtime, so you do not need to install .NET.
2. Download `CamPane-v0.1.1-android.apk` from the same release and install it on the device.

   ```powershell
   adb install -r CamPane-v0.1.1-android.apk
   ```

   You can also copy the APK to the device and open it there. If asked to allow apps from unknown sources, allow it (where this setting lives depends on the Android version and the device). You can turn it back off after installing.

Use the same version on the PC and the device.

> [!NOTE]
> - The PC exe is not signed, so SmartScreen may ask for confirmation the first time you start it.
> - The APK is **a provisional build signed with a debug key**. Once a build signed with the real key is released, you will need to uninstall it and install again.

## Using it

### First connection (pairing)

1. Connect the device to the PC by USB and start `CamPane.App.exe` on the PC.
2. On the PC, press **Add device**. It waits 120 seconds for a request from the device.
3. On the device, open CamPane and tap **Add PC**.
4. A 6-digit number appears on both. **If they match**, press **Allow** on the PC. If they do not, press **Deny**.

Pairing only works while the device is connected by USB (not over LAN).

### Showing the camera

1. Tap **Show** on the device. The first time, it asks for the camera permission.
2. A window titled "CamPane — device name" opens on the PC and shows the video.
3. To finish, tap **Stop** on the device or close the video window on the PC. Either one stops the device's camera.

If the connection drops, the device closes the camera and goes back to the home screen. It does not reconnect by itself, so that the camera never starts without you knowing. Tap **Show** again.

### Controlling the video window

Use the bar that appears when the mouse is over the window, the right-click menu, or these keys.

| Key | What it does |
|---|---|
| `T` | Always on top |
| `M` | Mirror |
| `R` | Rotate 90 degrees right |
| `B` | Hide the frame (press again to bring it back) |
| `S` | Take a snapshot. Saves `CamPane_<date and time>.png` in `Pictures\CamPane` (you can change the folder in the settings) |
| `Esc` | Close the window (this stops the device's camera too) |

### Connecting over LAN

Pair once over USB, then turn on **Connect over LAN** in the settings on the PC. **If Windows Firewall asks, allow private networks only.** Do not allow public networks (such as Wi-Fi in stations or shops).

The device tries USB, then the last address, then the address you entered, then a search on the LAN. If it cannot find the PC, enter the PC's IPv4 address in the settings on the device.

### Where data is kept

| Location | Contents |
|---|---|
| `%APPDATA%\CamPane` | Settings (`settings.json`), the PC's identity key (`identity.bin`, protected with Windows DPAPI so that only that user can read it), the list of paired devices (`devices.json`) |
| `%LOCALAPPDATA%\CamPane\logs` | Logs (`campane-<date>.log`; a new file every 5 MB, files older than 14 days are deleted at startup, 50 MB in total) |
| `Pictures\CamPane` | Pictures you saved with the snapshot button |
| Private storage of CamPane on the device | The device's identifier, information about paired PCs, the device's settings and logs |

## Safety and privacy

The app:

- The device app asks for only three permissions: `INTERNET`, `ACCESS_NETWORK_STATE` and `CAMERA`.
- All traffic uses TLS 1.2 or later, even over USB, and only paired devices get through. Listening on the LAN is off by default; while it is off, the PC listens on `127.0.0.1` only.
- The PC does not answer searches from devices that are not paired.
- The contents of the video are never written to the logs. The logs do contain the device's name and IP addresses.
- **A snapshot shows your room.** Delete it when you no longer need it.

The probes:

- **The recorded video shows your room. When you are done, delete the file on both the device and the PC.**
  - Device: `adb shell rm <saved path>`, or uninstall the app, which removes its whole storage folder.
  - PC: delete the file you copied with `adb pull`.
- The only permission the Android probe asks for is `CAMERA`, and it does not use the network.
- The PC probe never writes decoded pictures to disk. Only `serve` uses the network, and it listens on `127.0.0.1` only.
- `.gitignore` keeps video files (`*.h264` and others) out of the repository.

## What the measurements showed

Checked on a dtab d-01J (Android 7.0) and a Windows PC.

- **The app itself** (v0.1.0, USB): at 1280x720, 30 fps, the first frame could already be decoded and no frames were dropped. The delay from sending on the device to decoding on the PC was about 3 ms (this does not include the camera, the compression, or the time to draw on screen).
- **Connecting the camera directly to the encoder's input surface produced no frames at all.** The camera HAL would not accept the encoder's input surface as an output.
- **Putting SurfaceTexture and OpenGL ES in between (camera → SurfaceTexture → GL draws onto the encoder's input surface) worked at 1280x720, 30 fps.** 149 frames came out in 5 seconds. The app works this way too.
- **The encoder produced Constrained Baseline even when Main was requested.** It did not reject Main when configured.
- **The Microsoft H.264 decoder on the PC held back about 35 pictures before outputting anything, for video whose SPS has no VUI (reordering information).** The dtab encoder's output has no VUI.
  - With low-latency mode (`CODECAPI_AVLowLatencyMode`), it held back 17.
  - Also writing `max_num_reorder_frames=0` into the SPS brought it down to 1. The app writes this into the SPS of the video it receives before decoding.

## Measurement tools (probes)

These were made to settle the design. They record 5 seconds on the device, save the compressed video to a file, and then decode that file on the PC to count frames or play it back in a loop in a window. You do not need them to use the app.

The Android probe running on a dtab d-01J (the camera and encoder lists):

<img src="docs/images/android-probe.png" width="360" alt="Screen of the Android probe, listing camera sizes and the profiles and supported sizes of two H.264 encoders">

### Getting the probes

| Side | Where to find it |
|---|---|
| PC (`CamPane.Probe.exe`) | In `CamPane-v0.1.1-win-x64.zip` from the [v0.1.1 release](https://github.com/takosasi-dev/cam-pane/releases/tag/v0.1.1), next to the app |
| Android (`CamPane-Probe-v0.0.1-android.apk`) | On the [v0.0.2 release](https://github.com/takosasi-dev/cam-pane/releases/tag/v0.0.2). It is a separate app from the main APK, and **a provisional build signed with a debug key** |

```powershell
adb install CamPane-Probe-v0.0.1-android.apk
```

For the PC probe, open PowerShell in the extracted folder (no administrator rights needed) and run `.\CamPane.Probe.exe` with no arguments to see the usage.

The flow is: record 5 seconds on the device → copy the file to the PC → count with `decode` → show it in a window with `show` → delete the video files.

### 1. Record 5 seconds on the device

Open the app "CamPane Probe". It lists the device, its cameras and its encoders. Tap **"5 秒圧縮して保存"** (encode 5 seconds and save) to record 5 seconds with the back camera (or the first camera if there is no back camera), compress it, and save it to a file. The first time, it asks for the camera permission.

- It uses the GL path (camera → SurfaceTexture → GL → encoder).
- If 1280x720 at 30 fps fails, it prints the reason and tries once more at 640x480.
- If the app goes to the background or the screen turns off while recording, it stops and closes the camera. The partial file is deleted.

You can also start it from adb (run it once from the button first and grant the camera permission):

```powershell
adb shell am start -n io.github.takosasidev.campane.probe/.MainActivity --es action encode         # via GL
adb shell am start -n io.github.takosasidev.campane.probe/.MainActivity --es action encode-direct  # direct (for comparison)
```

Every line on screen also goes to logcat (tag `CamPaneProbe`). On success the screen shows "保存したパス" (saved path). Files go into this folder, named `campane_probe_<datetime>.h264`:

```text
/storage/emulated/0/Android/data/io.github.takosasidev.campane.probe/files/
```

### 2. Copy the file to the PC

Use `adb pull` (copying it over USB file transfer has not been checked).

```powershell
# Example (use the file name from the "saved path" line on screen)
adb pull /storage/emulated/0/Android/data/io.github.takosasidev.campane.probe/files/campane_probe_20260101_120000.h264
```

### 3. The PC probe

| Subcommand | What it does |
|---|---|
| `decoders` | Lists the Media Foundation H.264 decoders |
| `decode <file>` | Decodes the file in 4 ways of feeding it and compares the frame count and how many pictures the decoder holds back. No window |
| `show <file>` | Decodes the file and loops it at about 30 fps in a window titled "CamPane Probe". Ends when you close the window or after 10 minutes |
| `serve` | Receives video from the device without a window, using the same code as the app, and prints only the number of decoded frames, the fps and the delay. Pictures are not saved |

`decode` and `show` read raw H.264 (Annex B) files up to 200 MB. Even on failure the exit code stays 0; the reason is on a line starting with `失敗:` (failed).

How to read the comparison at the end of `decode`:

| Row | How it feeds the decoder | What to look at |
|---|---|---|
| (a) | One NAL unit at a time, as is | Baseline |
| (b) | With low-latency mode (`CODECAPI_AVLowLatencyMode`) | Fewer pictures held back than (a)? |
| (c) | As (b), plus one whole picture per sample | Does the way of feeding change it? |
| (d) | As (c), plus `max_num_reorder_frames=0` written into the SPS | Down to 0–1 pictures? |

The "絵に直すと" (in pictures) value in the "遅れ" (lag) column is how many pictures the decoder held back. 0–1 means nothing is held back. Example output (the 5-second video from the dtab d-01J; the file name is made up and some lines are shortened):

```text
> .\CamPane.Probe.exe decode campane_probe_20260101_120000.h264
ファイル: campane_probe_20260101_120000.h264  152804 バイト
絵: 149 枚(スライスの first_mb_in_slice が 0 の所で区切った)
...
比べ(...):
  (a) 今のまま:         ... 遅れ 中央値 64・最大 70 NAL、絵に直すと 中央値 32・最大 35 枚(120 枚で) / 復号 149 枚 ...
  (b) 低遅延:           ... 遅れ 中央値 34・最大 34 NAL、絵に直すと 中央値 17・最大 17 枚(132 枚で) / 復号 149 枚 ...
  (c) 低遅延+1 枚ずつ:  ... 遅れ 中央値 17・最大 17 サンプル、絵に直すと 中央値 17・最大 17 枚(132 枚で) / 復号 149 枚 ...
  (d) (c)+SPS 書き足し: ... 遅れ 中央値 1・最大 1 サンプル、絵に直すと 中央値 1・最大 1 枚(148 枚で) / 復号 149 枚 ...
  デコーダーは (a)〜(d) とも同じ: Microsoft H264 Video Decoder MFT {62ce7e72-4c71-4d20-b15d-452831a87d9d}
```

`show` opens a window. It is there so you can pick that window in Discord screen share or a recorder and check that the video does not turn black (this has not been checked on the author's side yet).

```powershell
.\CamPane.Probe.exe show campane_probe_20260101_120000.h264   # example
```

`serve` receives video from the main app on the device (not from the probe app). Exit the PC app first, and open the USB port yourself.

```powershell
adb reverse tcp:47817 tcp:47817
.\CamPane.Probe.exe serve --pair      # first time: accept pairing for 120 seconds
.\CamPane.Probe.exe serve             # from the second time on
```

With `--pair`, a line `PAIR-CODE <6 digits>` appears when you tap Add PC on the device. Type the 6 digits shown on the device; it is allowed only if they match. There are also `--port <number>` and `--seconds <seconds>`. Type `k` to ask for a keyframe, `s` to stop the video, and `q` to quit.

### 4. Delete the video files

When you are done, delete the file on both the device and the PC (see [Safety and privacy](#safety-and-privacy)).

## Building from source

| Side | Requirements | Command | Output |
|---|---|---|---|
| PC | Windows 11 x64, .NET 10 SDK | `dotnet build pc\CamPane.sln -c Release` | App: `pc\src\CamPane.App\bin\Release\net10.0-windows\win-x64\CamPane.App.exe`<br>Probe: `pc\src\CamPane.Probe\bin\Release\net10.0-windows\win-x64\CamPane.Probe.exe` |
| Android | JDK 17, Android SDK | `cd android; .\gradlew.bat assembleDebug` | App: `android\app\build\outputs\apk\debug\app-debug.apk`<br>Probe: `android\probe\build\outputs\apk\debug\probe-debug.apk` |
| Release files | Both of the above | `powershell -ExecutionPolicy Bypass -File tools\publish.ps1` | In `dist\`: the PC folder and zip with .NET bundled, and the device APK |

- An exe built with `dotnet build` does not bundle the runtime, so the PC that runs it needs .NET 10.
- To run the tests: `dotnet test pc\CamPane.sln -c Release`, and `.\gradlew.bat testDebugUnitTest` in the `android` folder.
- For Android, put the Android SDK location in `android\local.properties` (this file is not committed).

```properties
# Example. Use your own SDK location
sdk.dir=C\:\\Android\\Sdk
```

## Documents

- How the PC and the device talk to each other: [docs/protocol.md](docs/protocol.md) (Japanese)
- Changes: [CHANGELOG.md](CHANGELOG.md) (Japanese)
- Manual for the probes (PDF, Japanese): `CamPane-Probe-manual-ja.pdf` on the [v0.0.2 release](https://github.com/takosasi-dev/cam-pane/releases/tag/v0.0.2). For the app itself, see [Using it](#using-it) above.

## License

MIT ([LICENSE](LICENSE)). Licenses of the libraries used and of the bundled runtime are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md), with the full texts in [licenses/](licenses/).
