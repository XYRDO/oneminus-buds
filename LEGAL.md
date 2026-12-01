# Legal & Open-Source Interoperability Notice

## 1. Non-Affiliation & Trademark Notice

**OneMinus + Buds** is an independent, unofficial open-source project released under the **MIT License**. It is **not affiliated with, endorsed by, sponsored by, or connected to OnePlus Technology, OPPO, realme, Samsung, Google, Apple, or any hardware OEM**.

- Any reference to hardware product IDs or protocol families (such as OPOv1 Bluetooth Classic RFCOMM / `064414` compatible wireless earbuds) is strictly descriptive to indicate technical interoperability on user-owned hardware.
- This repository contains **zero OEM brand trademarks or logos**, using original `1-` studio emblems (`assets/cursor-oneminus*.svg`) and original procedural Three.js geometry (`buds3d.js`).

## 2. Clean-Room Interoperability & Copyright Compliance

OneMinus + Buds is designed to respect software copyright, anti-circumvention, and hardware safety boundaries:

1. **Zero Proprietary Code or Assets:** No vendor Android APK files, compiled binaries, decompiled source code, proprietary UI graphics, or copyrighted firmware images are included or redistributed.
2. **Interoperability Protocol Only:** Every C#, JavaScript, and CSS module in this project is original MIT-licensed source code implementing standard Bluetooth Classic RFCOMM (`AF_BTH` / SPP UUIDs) and OPOv1 wire-protocol framing (`0xAA` LEB128 headers) solely for local hardware control (battery, wear telemetry, ANC, 6-band EQ, BassWave, touch mapping, dual-host status).
3. **No DRM or Encryption Circumvention:** No access-control cryptography or DRM mechanisms are bypassed.
4. **Firmware Safety Guardrail (`0x03xx` Blocked):** All `0x03xx` OTA firmware update commands are explicitly rejected in `Services/BudsSessionService.cs` and in the UI Protocol Inspector.
5. **Privacy & Zero Telemetry:** The local bridge binds strictly to `127.0.0.1` (loopback). No user accounts, device MACs, or telemetry leave the user's machine. Optional update checks query only GitHub's public `releases/latest` endpoint and accept installers only from `https://github.com/XYRDO/oneminus-buds/releases/`.
