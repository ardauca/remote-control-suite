# iPhone → Windows Remote Control Suite v2.0

[![.NET 10](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![React 19](https://img.shields.io/badge/React-19.0-61dafb?style=flat-square&logo=react)](https://react.dev/)
[![TypeScript](https://img.shields.io/badge/TypeScript-5.7-3178c6?style=flat-square&logo=typescript)](https://www.typescriptlang.org/)
[![Vite](https://img.shields.io/badge/Vite-6.4-646cff?style=flat-square&logo=vite)](https://vitejs.dev/)
[![Tailwind CSS](https://img.shields.io/badge/Tailwind_CSS-3.4-38bdf8?style=flat-square&logo=tailwindcss)](https://tailwindcss.com/)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20%7C%20iOS%20Safari-0078d4?style=flat-square)](https://github.com/ardauca/remote-control-suite)
[![Security](https://img.shields.io/badge/Security-QR%20%2B%20PIN%20%2B%20Approval-emerald?style=flat-square)](docs/PROTOCOL.md)
[![License](https://img.shields.io/badge/License-MIT-green.svg?style=flat-square)](LICENSE)

LAN-first, cloud-free PC remote control suite for iPhone (Safari / PWA) and Windows 10/11. Built for fast local discovery (`.local` mDNS), optional zero-port-forward remote access via Tailscale, Turkish/English localization, and hardened device-level security.

---

## Key Features (v2.0)

### Connectivity & Discovery
* **Permanent `.local` Address (Built-in mDNS Responder):** Connect via `http://<pc-name>.local:52520` even when DHCP changes your PC's LAN IP.
* **Tailscale Remote Access (Optional, Free):** WireGuard-encrypted access from anywhere without router port forwarding. Includes automatic `https://<pc>.<tailnet>.ts.net` detection, `tailscale serve --bg 52520` TLS guide ([docs/REMOTE_ACCESS_TAILSCALE.md](docs/REMOTE_ACCESS_TAILSCALE.md)), and dual **Home (`.local`) / Remote (Tailscale)** profiles with auto-fallback.
* **Wake-on-LAN Readiness:** Dashboard and phone client display the primary adapter MAC address with copy support for iOS Shortcuts / WoL apps (LAN-only; Safari PWAs cannot emit raw UDP magic packets).
* **Custom App & PWA Icons + TR/EN UI:** Zero-dependency Turkish (default) and English localization across both the Windows dashboard and the iPhone PWA.

### 5-Tab iPhone Experience
1. **Touchpad (`remote`):** ProMotion-tuned relative cursor control, tap-vs-hold buttons (no stuck clicks), instant 1-finger tap click, dedicated inset vertical scroll wheel strip (left/right side toggle), smooth 2-finger vertical + horizontal scroll (`precise: true`), Drag Lock banner, and persisted speed/direction preferences.
2. **Ekran (`screen`):** Live **DXGI Desktop Duplication** capture (`~2 ms` host capture) with automatic GDI fallback, adaptive bitrate/resolution streaming (ABR), dynamic cursor shape overlays, multi-monitor switching, direct touch with non-blocking `screen.textInputFocus` detection, 3-way **Click / Scroll / Zoom** dock, 90° rotation, fullscreen, and PC audio streaming (`AUD0` WASAPI capture + WebRTC capability negotiation).
3. **Klavye (`keyboard`):** Unicode typing (full Turkish `ç, ğ, ı, İ, ö, ş, ü` support), modifier latches, shortcuts, function keys, and clipboard paste integration.
4. **Medya (`media`):** Master volume, per-app/system mute, GSMTC media transport controls, and a customizable **Stream Deck** tile grid persisted in `%LocalAppData%\RemoteControlSuite\deck.json`.
5. **Daha (`more`):**
   * **Dosyalar:** Token-authenticated browse, chunked upload (up to 250 MB to `Downloads\RemoteSuite`), and range-enabled download restricted to allowed roots (`desktop`, `downloads`, `documents`, `pictures` + optional `files-config.json`).
   * **Pencereler:** Win32 top-level window switcher with focus, minimize, maximize, close, and protected force-close.
   * **Sistem:** Subscription-driven live telemetry (CPU, RAM, disks, network RX/TX, uptime, best-effort GPU) and DDC/CI / WMI monitor brightness control.
   * **Güç & Bağlantı:** Lock, Sleep, Restart, Shutdown, connection profile switcher, clipboard sync, WoL MAC copy, and **Revoke All Sessions**.

### Security & Operations
* **QR Pairing + 6-Digit PIN + Device Approval:** Windows dashboard renders a live QR code (`/?pair=XXXXXX`) for both `.local` and Tailscale URLs. New pairings trigger a top-most Windows **Allow / Deny** dialog with a 30-second auto-deny countdown (skipped in headless/test runs when `Agent:AuthToken` is configured).
* **Token Lifecycle & Capabilities:** SHA-256 hashed 256-bit tokens stored in `%LocalAppData%\RemoteControlSuite\pairings.json`, brute-force IP lockout (5 failures / 5 min), 90-day inactivity expiry, `Revoke Selected` and `Revoke All` (`auth.revokeAll` + immediate socket disconnect), and capability enforcement (`input.control`, `media.control`, `volume.control`, `power.control`, `screen.read`, `clipboard.sync`, `files.transfer`, `deck.control`, `system.inspect`).
* **Hardened Input & Rate Limiting:** Modern `SendInput` with 12 ms click gap, automatic stale key & mouse button release (15 s), dedicated Tier 1b scroll rate-limit bucket (120/s), and disconnect safety release.
* **Rolling Logs, Update Check & Optional UAC Task:** Daily rolling logs in `%LocalAppData%\RemoteControlSuite\logs\agent-yyyyMMdd.log` (7-day retention) plus timestamped crash logs, passive GitHub Releases update check (`latestVersion` / `updateAvailable` / `updateUrl` on `/api/health`), and optional user-approved `RemoteControlSuiteElevated` Task Scheduler startup (`--tray`, `RL HIGHEST`).

---

## Quick Start

### 1. Run on Windows
1. Extract the package or run `publish\RemoteAgent.exe` (or pass `--tray` to start minimized to the notification area).
2. Allow inbound access on **Private networks** when Windows Firewall prompts.
3. Closing the dashboard with **X** hides it to the system tray while keeping Kestrel, mDNS, and connected devices active.

### 2. Pair from iPhone
1. Ensure your iPhone is on the same Wi-Fi (or connected to the same Tailscale tailnet).
2. Scan the QR code from the Windows dashboard (or open `http://<pc-name>.local:52520` in Safari and enter the 6-digit PIN).
3. Approve the device in the Windows confirmation dialog.
4. Tap **Share → Add to Home Screen** (*Ana Ekrana Ekle*) for the standalone PWA experience.

For remote access over Tailscale HTTPS and Wake-on-LAN setup, see [docs/REMOTE_ACCESS_TAILSCALE.md](docs/REMOTE_ACCESS_TAILSCALE.md). For standard Windows installation details, see [docs/INSTALL_WINDOWS.md](docs/INSTALL_WINDOWS.md).

---

## Building, Local Deploy & Packaging

### Target Framework Note
`server/RemoteAgent/RemoteAgent.csproj` targets `net10.0-windows10.0.19041.0` for CI and official portable releases. If your local PC only has the **.NET 9 SDK**, build with `-p:TargetFramework=net9.0-windows10.0.19041.0` (do not modify the `.csproj`).

### One-Command Local Deploy
`scripts/deploy-local.ps1` auto-detects `.NET 10` vs `.NET 9`, builds the React client (`tsc --noEmit` + `npm run build`), builds and publishes `RemoteAgent` to `publish/`, restarts `publish\RemoteAgent.exe --tray` persistently, and verifies both localhost and `.local` `/api/health`:

```powershell
# Full build, publish, restart, and health check
powershell -ExecutionPolicy Bypass -File scripts/deploy-local.ps1

# Restart existing published binary without rebuilding
powershell -ExecutionPolicy Bypass -File scripts/deploy-local.ps1 -SkipBuild
```

### Portable Release ZIP (.NET 10 SDK required)
```powershell
powershell -ExecutionPolicy Bypass -File scripts/publish-windows.ps1
```

---

## Verification Suite

Run against a local host (some interactive checks use `Agent__AuthToken=test_benchmark_token_2026` and `Agent__RequireApprovalForNewDevices=false`):

```powershell
node scripts/verify-phase1.js           # Health API & PWA serving
node scripts/verify-websocket.js        # WebSocket handshake & heartbeat
node scripts/verify-auth-security.js    # PIN pairing, lockout, token & capability checks
node scripts/verify-mouse.js            # Cursor deltas, clicks & scroll
node scripts/verify-keyboard.js         # Keys, shortcuts & Unicode text
node scripts/verify-rate-limiting.js    # Token-bucket burst enforcement
node scripts/verify-screen.js           # DXGI/GDI streaming, cursor & touch accuracy
node scripts/verify-media-volume.js     # WASAPI audio & GSMTC media actions
node scripts/verify-mdns.js             # UDP .local mDNS responder & CORS rules
node scripts/verify-touchpad-safety.js  # Precise scroll bucket, hold safety & async touch
node scripts/verify-clipboard-files.js  # Clipboard sync & traversal-safe file API
node scripts/verify-deck-windows.js     # Stream Deck, window switcher, telemetry & brightness
node scripts/verify-webrtc-audio.js     # WebRTC capabilities, ABR stream & AUD0 audio packets
node scripts/benchmark-screen.js        # Frame rate, latency & bandwidth benchmark
```

---

## License
This project is licensed under the [MIT License](LICENSE).
