# Security Policy

## Local-Only & Privacy-First Design

- **Loopback Isolation:** The Windows service binds strictly to `127.0.0.1` (localhost) and never listens on external network interfaces.
- **Zero Telemetry:** No analytics, crash dumps, Bluetooth MAC addresses, or user data leave the machine. Update checks query only GitHub's public `XYRDO/oneminus-buds` latest release endpoint and reject any installer URL outside `https://github.com/XYRDO/oneminus-buds/releases/`.
- **Firmware Safety Guardrail:** All `0x03xx` OTA / firmware flashing commands are hard-blocked inside `Services/BudsSessionService.cs` and cannot be invoked via the REST API or Developer Mode sender.

## Reporting a Vulnerability

Open a private GitHub security advisory or issue without attaching raw Bluetooth paired-device dumps that contain personal names or MAC addresses.
