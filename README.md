# PULSO

**Mirror and control your iPhone from one Windows app over USB.**

PULSO is a standalone Windows 10/11 x64 app. Install it, plug in your iPhone, tap **Trust This Computer**, and you can mirror the screen and control the phone with your mouse, keyboard, multitouch gestures and custom key mappings, all from one window. It needs no separate Mirract install, no local HTTP API and no API keys.

PULSO is a GPL-3.0 derivative of [Mirract](https://github.com/RayrenSX/iPhoneMirror) and reuses its native USB, video and input engine.

- **[PULSO overview, iOS 18 compatibility and device test checklist](docs/PULSO.md)**
- [Upstream Mirract README](README.en.md) · [User guide](docs/en/USER_GUIDE.md) · [Architecture](docs/en/ARCHITECTURE.md)

## Download

Get `Pulso-Setup-v<version>-x64.exe` (installer) or `Pulso-v<version>-win-x64` (portable) from the latest **Windows x64 build validation** run under the Actions tab, or from Releases.

## Build from source

```powershell
./build.ps1 -Configuration Release
./scripts/build_installer.ps1 -SkipAppBuild
```

See [docs/PULSO.md](docs/PULSO.md#build) and the [upstream build requirements](README.en.md#build-from-source).

## License

GPL-3.0-only. See [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
