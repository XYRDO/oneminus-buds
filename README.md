# OneMinus + Buds (`v1.2.1`)

An independent, clean-room **MIT open-source** Windows desktop control studio and Three.js 3D workspace for OPOv1 Bluetooth Classic RFCOMM wireless earbuds — tune ANC, 6-band custom EQ, BassWave, touch gestures, multi-host connections, and live per-bud telemetry directly from Windows without needing your phone.

- **Interactive 3D Web Demo (GitHub Pages):** [xyrdo.github.io/oneminus-buds](https://xyrdo.github.io/oneminus-buds/)
- **Windows Installer (`OneMinusBuds-Setup.exe`):** [Latest Release Download](https://github.com/XYRDO/oneminus-buds/releases/latest/download/OneMinusBuds-Setup.exe)
- **Legal & Compliance Notice:** See [LEGAL.md](LEGAL.md)

---

## Legal Disclaimer & Why This Project Is Safe to Use

> **Unofficial Community Utility — Not Affiliated with Any OEM:** OneMinus + Buds is an independent clean-room open-source interoperability utility. It is not endorsed by or associated with OnePlus, OPPO, realme, or any hardware vendor.

How this repository stays legally & technically clean:
- **100% Original MIT Source Code:** Zero vendor APK code, zero proprietary libraries, zero OEM brand logos, and zero copyrighted firmware files.
- **Interoperability Scope Only:** Speaks standard Bluetooth Classic RFCOMM / OPOv1 wire framing solely to control hardware features on earbuds you lawfully own.
- **Firmware Safety Lock:** All `0x03xx` OTA firmware commands are hard-blocked (`Services/BudsSessionService.cs`).
- **Localhost Only:** Binds strictly to `127.0.0.1` with zero telemetry, zero ads, and zero personal data collection.
- **Built-In Update Detector:** Both the Windows app and `OneMinusBuds-Setup.exe` detect older installed versions automatically and prompt cleanly before upgrading.

---

## Features

- **Real-Time Telemetry & Proximity Sync:** Left, Right, and Case battery rings, charging flags, and per-bud wear states (`In Case`, `Out of Case`, `In Ear`).
- **Interactive Three.js 3D Studio Stage:**
  - Articulated charging case + twin sculpted earbuds in **Starry Black**, **Soft Jade**, and **Moonlight Pearl**.
  - Accurate physical transitions for **Open Case Only** (lid opens while both buds stay seated), **Left Bud Out**, **Right Bud Out**, **Both Buds Out**, **Close Case**, **Fast Pair Popup**, **Connecting**, and **Pairing**.
  - Spring-damped choreography (**Liquid Apple**, **Classic Popup**, **360° Showcase**, **Magnetic Snap**, **Zero-G Float**, **Acoustic Kinetic**) with pointer-reactive scene lighting.
- **Liquid Glass UI, Themes & Custom `1-` Cursor:**
  - Instant **Dark** / **Light Liquid Glass** modes, **Clean UI** minimalist toggle, and custom **OneMinus (`1-`)** vector cursor toggle.
- **Complete Audio & Hardware Tuning:**
  - **Noise Control:** Deep, Moderate, Mild, Auto/Smart, Transparency, Off, Hold Cycle rules, and Fit Test.
  - **6-Band EQ & BassWave:** Built-in EQ presets, 3 custom on-bud EQ slots (`62Hz–16kHz`), dynamic BassWave (`-10` to `+10`), Studio Quick Curves, and **Work Scenes**.
  - **Touch Controls & Multi-Host Switching:** Left/Right tap & hold remapping, wear detection, Game Mode, Dual Connection, host switching, and **Find Buds** chime.
- **Per-App Ear Splitter (Windows WASAPI `IChannelAudioVolume`):**
  - Route active Windows audio sessions individually to **Left Ear Only (L)**, **Both Stereo (L+R)**, or **Right Ear Only (R)** directly inside `OneMinusBuds.exe` — ideal for listening to Edge YouTube in one ear while playing Chrome, Spotify, or USB mobile audio (`scrcpy` / Phone Link) in the other ear (also simulated interactively in the GitHub Pages demo).
- **Collapsible Bottom Developer Mode:** Inspect capability bitmaps, raw wear codes, quick diagnostic queries (`0100`–`0112`), safe raw frames, and live TX/RX packets.
- **Smart Version Upgrade Prompt:** Checks installed Registry/App versions cleanly in `OneMinusBuds-Setup.exe` (including seamless upgrade cleanup of older builds) and via GitHub Releases inside the app & system tray.

---

## Architecture

| Module | Responsibility |
| --- | --- |
| `Bluetooth/BtDeviceDiscovery.cs` | Enumerates paired Windows Bluetooth Classic devices (`bthprops.cpl`) and checks vendor SDP UUIDs (`0x079A`) |
| `Bluetooth/BtRfcommClient.cs` | Manages asynchronous Winsock `AF_BTH` RFCOMM sockets |
| `Protocol/OpoWire.cs` | `0xAA` start-byte framing, LEB128 lengths, and sliced packet reassembly |
| `Protocol/OpoCodec.cs` | Builders and parsers for battery, wear, ANC, EQ, BassWave, gestures, devices, and bitmaps |
| `Audio/PerAppAudioSplitter.cs` | Enumerates Windows WASAPI audio sessions and sets per-app `IChannelAudioVolume` Left / Both / Right routing |
| `Services/BudsSessionService.cs` | Handshake, read-back verification, WebSocket broadcasting, and `0x03xx` OTA blocking |
| `Services/UpdateService.cs` | Privacy-safe GitHub Releases version check and verified installer updater |
| `Desktop/DesktopTrayApp.cs` | Single-instance guard, dynamic localhost port selection, Windows tray controls, and `--uninstall` |
| `wwwroot/` | Self-hosted Liquid Glass UI + Three.js studio |
| `docs/` | Serverless GitHub Pages 3D HTML demo (`./` relative paths + simulated OPOv1 engine) |
| `installer/` | Self-contained `win-x64` Setup Wizard with existing-version upgrade prompt |

---

## Build & Run from Source (Windows)

Requirements: **.NET 8 SDK** (`win-x64`) on Windows 10/11.

```powershell
# 1. Build and run clean-room protocol unit tests (14/14 anonymized tests)
dotnet build OneMinusBuds.csproj
dotnet run --no-build --project OneMinusBuds.csproj -- --test

# 2. Launch Windows desktop app
dotnet run --project OneMinusBuds.csproj

# 3. Or run headless HTTP/WebSocket bridge on http://127.0.0.1:5188
dotnet run --project OneMinusBuds.csproj -- --headless
```

### Packaging the Clean Offline Installer (`OneMinusBuds-Setup.exe`)

```powershell
dotnet publish OneMinusBuds.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o installer/stage/app
Get-ChildItem -Path installer/stage/app -Recurse -Include *.pdb,*.ps1 | Remove-Item -Force
Compress-Archive -Path installer/stage/app/* -DestinationPath installer/payload.zip -CompressionLevel Optimal -Force
dotnet publish installer/OneMinusBudsSetup.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o installer/out
```

---

## License

Released under the [MIT License](LICENSE). Clean-room interoperability implementation.
