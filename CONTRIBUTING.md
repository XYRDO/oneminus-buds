# Contributing to OneMinus + Buds

Pull requests, clean-room wire-protocol documentation, and UI refinements are welcome.

## Repository Layout

- `Bluetooth/` — Win32 Bluetooth Classic discovery (`bthprops.cpl`) and Winsock `AF_BTH` RFCOMM socket client.
- `Protocol/` — OPOv1 `0xAA` LEB128 wire framer (`OpoWire.cs`), builders/decoders (`OpoCodec.cs`), and device capability models (`BudsModels.cs`).
- `Audio/` — Windows WASAPI per-app `IChannelAudioVolume` Ear Splitter (`PerAppAudioSplitter.cs`).
- `Services/` — Persistent session management, OTA `0x03xx` guardrail (`BudsSessionService.cs`), and release update checker (`UpdateService.cs`).
- `Desktop/` — Windows system tray quick controls, single-instance lock, and self-uninstaller (`DesktopTrayApp.cs`).
- `wwwroot/` — Real-time Liquid Glass UI + Three.js 3D studio served over localhost HTTP/WebSocket.
- `docs/` — Static GitHub Pages HTML interactive 3D showcase + download site.
- `installer/` — Self-contained offline Windows Setup Wizard (`OneMinusBuds-Setup.exe`) with automatic upgrade prompt.
- `Tests/` — Offline anonymized protocol unit test suite (`dotnet run -- --test`).

## Contributor Rules

1. **Zero Personal Captures:** Never commit real Bluetooth MAC addresses, serial numbers, or personal hostnames; use synthetic locally administered MACs (`02:00:00:00:00:XX`).
2. **Clean-Room MIT Code Only:** Do not copy decompiled vendor APKs, GPL/AGPL code, or trademarked OEM logos/graphics.
3. **Keep Safety Guardrails Intact:** Preserve `0x03xx` OTA blocking in `BudsSessionService.cs` and `Services/UpdateService.cs` release URL pinning.
4. **Verify Tests Before PR:**
   ```powershell
   dotnet build OneMinusBuds.csproj
   dotnet run --no-build --project OneMinusBuds.csproj -- --test
   ```
