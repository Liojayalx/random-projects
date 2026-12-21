# PULSO

PULSO is a standalone Windows app for mirroring and controlling an iPhone over USB. It is a GPLv3 derivative of [Mirract](https://github.com/RayrenSX/iPhoneMirror) (revision `ac95e6f6ffdbd41d96505e6e177459b541bc6c0f`). PULSO uses Mirract's native USB, decoding and input code directly, inside one process tree. It does not talk to a separately installed Mirract.

## What changed from Mirract

| Area | PULSO |
| --- | --- |
| Executable | `Pulso.exe` (WPF app). Helpers ship next to it and run hidden: `iUsbBridge.exe`, the driver manager and the native core DLL. |
| Installer | `Pulso-Setup-v<version>-x64.exe` (Inno Setup). It uses its own AppId, so it installs alongside Mirract without replacing it. |
| Local HTTP Automation API | Removed. The loopback API host is forced off, its settings panel is hidden, `--automation-background` is ignored, and the Python SDK and MCP server are deleted. PULSO has no API key and opens no API port. |
| Updates | The updater checks only this repository's GitHub releases. It never installs Mirract builds. |
| Branding | The window title, tray, installer, AirPlay receiver name (`PULSO AirPlay`) and virtual camera are renamed. |

Internal process communication remains local and private. The app talks to `iUsbBridge.exe` over stdin and stdout pipes, and to the native core in-process. Windows Explorer drive mapping is an optional feature that you start yourself. It serves WebDAV on loopback and is not an API that PULSO depends on.

## Verified in CI

Every push builds on `windows-latest`, runs the native (33 CTest) and managed test suites, then launches the published `Pulso.exe` for 25 seconds. The smoke test checks that:

- `Pulso.exe` and `iPhoneMirror.Driver.exe` are GUI-subsystem (windowed) executables, and the ProductName is `PULSO`.
- The bundle ships `tools/iUsbBridge.exe`, `iPhoneMirror.Core.dll`, the libusb runtimes, the VC++ runtime, `LICENSE` and `THIRD_PARTY_NOTICES.md`, and no `iPhoneMirror.exe`.
- The app starts and stays running. On a clean machine it opens the **First run setup** window.
- It spawns no console processes and opens no loopback listener or port 17890.

The UxPlay AirPlay fallback is bundled (`-IncludeUxPlayRuntime`). PULSO downloads nothing from Mirract. Optional GPU frame generation, a preview feature that is off by default, installs only from a verified archive that you place beside `Pulso.exe`. It contains NVIDIA DLSS and AMD FSR binaries whose redistribution terms PULSO does not assume.

CI also opens the built-in PULSO editor in WebView2, presses **Aplicar a Pulso**, checks that the profile reaches the native mapping (5 keys plus WASD and camera), and uploads screenshots in the `Pulso-editor-test` artifact.

## PULSO control editor

`pulso-editor/Pulso.html` is PULSO's own control editor. It has the dark interface, the drag-to-place key layout, test mode and a **Mapeo de teclado** dialog with these settings: enable mapping, block mapped keys, WASD stick and mouse camera, click-to-set joystick and view centers, joystick radius, sensitivity, and invert vertical axis. The editor only designs profiles. It no longer talks to Mirract and needs no key or local server.

The editor is built into `Pulso.exe`. Open **Settings → Control → Keyboard mapping → PULSO editor**. It runs in its own window (Microsoft WebView2, not a browser), loaded from a copy embedded in the executable and served from a private virtual host with no network or local server. **Aplicar a Pulso** applies the profile directly to the native mapping. If the WebView2 Runtime is missing, which is rare on Windows 10 and 11, PULSO says so, and the import path below still works.

Outside the app, you can also select **Exportar perfil** in the editor. Then, in `Pulso.exe`, open **Settings → Control → Keyboard mapping → Import PULSO profile**. The app converts the profile into its native mapping (`src/App/Services/PulsoProfileImport.cs`) and sends the gestures over USB with real multitouch. M1/M2 bindings fire while F2 mouse aiming is on (the game camera owns the mouse); otherwise a click taps the phone where you click.

## Edit controls on the phone (BlueStacks-style)

While mirroring, select **Edit controls** in the top bar. The mirrored phone becomes the editor:
- Click the screen and press a key to add a spot. **Tab** switches between tap and hold, and right-click assigns M2.
- Hover over a spot and press another key to change it. **Del** removes the spot.
- Drag a spot to move it.
- **Esc** finishes editing.

Every change saves immediately through the normal mapping validation, which checks conflicts, duplicates and the WASD reservation. During play, the same layer shows the keys and the WASD and F2 hints over the game.

## How it works

```mermaid
flowchart LR
    Phone["iPhone (USB)"] -->|QuickTime screen capture interface| Core["Native core: libusb, H.264 decode, D3D11 render, WASAPI audio"]
    Phone -->|usbmux / CoreDevice RSD| Bridge["iUsbBridge.exe (hidden): pairing, DDI, Universal HID"]
    App["Pulso.exe: UI, mapping editor, sessions"] --> Core
    App -->|stdin/stdout JSON| Bridge
```

- **USB communication and detection**: libusb-win32 filter on the QuickTime interface for video and audio. Apple's usbmux handles trust and services. The bundled driver manager installs the filter and checks Apple USB support.
- **Pairing**: uses iOS's standard **Trust This Computer** prompt. PULSO never bypasses it.
- **Hardware-accelerated rendering**: D3D11 video decoding with DirectComposition presentation. Software decoding is the fallback.
- **Input**: a Universal HID virtual digitizer and keyboard through CoreDevice, supporting up to five simultaneous touch contacts. The keyboard mapping editor (Settings → Control → Keyboard mapping) and the on-preview mapping overlay are kept.

## iOS 18 compatibility

| Feature | iOS 18 status | Requirement or limitation |
| --- | --- | --- |
| USB detection and trust | Supported | Unlock the phone and accept **Trust This Computer**. |
| USB screen mirroring and system audio | Supported | Upstream measured iPhone 12 (iPhone13,1) on iOS 18.7.8 at 1082×2340 and about 59 FPS. The capture filter driver is required. |
| Hardware-accelerated rendering | Supported | Needs a D3D11 GPU. Without one, PULSO falls back to software decoding. |
| Mouse and keyboard to touch (USB) | Supported, with conditions | iOS 17.4 or later (iOS 18 qualifies), **Developer Mode** turned on by the user, and a matching Personalized DDI. PULSO bundles the DDI, but Apple's personalization signing needs internet access the first time. |
| Simultaneous multitouch (up to 5 contacts) | Supported, with conditions | Same requirements as touch control. Uses the Universal HID "Direct multi-touch" mode. |
| Key mapping (game-style bindings) | Supported, with conditions | Requires USB or Wi-Fi touch control. Not available in Bluetooth mode. |
| Bluetooth pointer and keyboard | Supported | Needs a BLE-peripheral-capable PC adapter and AssistiveTouch on the phone. Single pointer only: no multitouch and no key mapping. |
| CoreDevice screen stream mirroring | **Unsupported on iOS 18** | iOS or iPadOS 27 or later only. On iOS 18, USB mirroring uses the QuickTime interface. |
| Input mode selector (Automatic, Direct, Indigo, Screen stream) | **Unsupported on iOS 18** | iOS 27 or later only. iOS 18 uses Direct multi-touch. |
| Control without Developer Mode | **Unsupported** | iOS gates HID injection behind Developer Mode. PULSO does not work around this. |
| DRM-protected or secure screens | **Unsupported** | iOS blanks protected video and secure fields during capture. This is by design. |
| Games with anti-cheat that reject virtual input | **Unsupported** | PULSO sends ordinary HID events and makes no attempt to hide or spoof them. |

## Prepare an iPhone on iOS 18

1. Install PULSO with `Pulso-Setup-v<version>-x64.exe`.
2. Connect the iPhone by USB, unlock it, and accept **Trust This Computer**.
3. On first launch, the setup wizard opens **Drivers**. Install the capture filter and Apple USB support when prompted. Do not use Zadig on the Apple parent device.
4. Select the iPhone under **Sources**, then choose **Start mirroring**.
5. To use touch control, turn on **Settings → Privacy & Security → Developer Mode** on the iPhone and restart it. Then start **Wired control** in PULSO and wait while it prepares the DDI.

## Physical device test checklist

These items still need a real device. Record the iPhone model, the iOS build and the PULSO version for each one.

- [ ] Device appears in **Sources** within 5 s of plugging in. It is removed and re-detected after unplugging and reconnecting.
- [ ] The Trust prompt appears. Declining it leaves the device unpaired, and PULSO shows that state.
- [ ] Mirroring starts. Record the resolution and FPS shown in the preview overlay. Rotate the phone and check that the preview follows.
- [ ] System audio plays on the PC.
- [ ] Task Manager shows GPU Video Decode usage while mirroring.
- [ ] With Developer Mode **off**, wired control reports that Developer Mode is required and sends no input.
- [ ] With Developer Mode **on**, the DDI mounts, and a click on the preview taps the phone at the same spot.
- [ ] Shift-drag performs a two-finger gesture, such as a pinch in Photos.
- [ ] Keyboard text appears in Notes. Shortcuts such as Home and app switcher work.
- [ ] A mapping profile made in the mapping editor moves the on-screen joystick (WASD) and fires taps from bound keys.
- [ ] No console window appears at any point. `netstat -ano` shows no listener on port 17890, the former Automation API port.
- [ ] Uninstalling removes the program files. The Apple drivers are kept unless you remove them in the driver manager.

## Build

On Windows 10 or 11 x64, use the toolchain listed in [the upstream README](../README.en.md#build-from-source):

```powershell
./build.ps1 -Configuration Release          # outputs/iPhoneMirror/Pulso.exe
./scripts/build_installer.ps1 -SkipAppBuild # outputs/releases/Pulso-Setup-v*-x64.exe
```

The `Windows x64 build validation` GitHub Actions workflow runs the same steps on `windows-latest`. It uploads the portable folder and the installer as artifacts.

## License

PULSO is distributed under GPL-3.0-only, the same as Mirract. The source for every build is this repository at the tagged commit. Third-party components keep their own licenses, listed in [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md). Apple, iPhone, iOS and QuickTime are trademarks of Apple Inc. PULSO is not affiliated with Apple or with the Mirract authors.
