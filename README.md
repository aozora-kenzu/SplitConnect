<div align="center">

<img src="src/SplitConnect.App/Assets/appicon.png" alt="SplitConnect Logo" width="96" height="96" />

<h1>SplitConnect v1 (v1.1.1)</h1>

<p><strong>Portable Windows Per-Application Network Adapter Router</strong><br />
Built with <strong>.NET 10</strong> + <strong>Avalonia UI 12</strong> &middot; Dual-Protocol SOCKS5 / HTTP CONNECT + <code>IP_UNICAST_IF</code> &amp; Bound DNS &middot; Zed-Inspired Dark Dock UI &amp; Ioskeley Mono</p>

<p>
  <a href="https://github.com/aozora-kenzu/SplitConnect/actions/workflows/ci.yml"><img src="https://badges.botsec.dev/github/actions/workflow/status/aozora-kenzu/SplitConnect/ci.yml?logo=githubactions&amp;logoColor=white" alt="CI" /></a>
  <a href="https://github.com/aozora-kenzu/SplitConnect/actions/workflows/release.yml"><img src="https://badges.botsec.dev/github/actions/workflow/status/aozora-kenzu/SplitConnect/release.yml?logo=githubactions&amp;label=release&amp;logoColor=white" alt="Release build" /></a>
  <a href="https://github.com/aozora-kenzu/SplitConnect/releases"><img src="https://badges.botsec.dev/github/v/release/aozora-kenzu/SplitConnect?logo=github&amp;logoColor=white" alt="Release" /></a>
  <a href="https://github.com/aozora-kenzu/SplitConnect/commits/main"><img src="https://badges.botsec.dev/github/last-commit/aozora-kenzu/SplitConnect?logo=github&amp;logoColor=white" alt="Last commit" /></a>
</p>

<p>
  <a href="LICENSE"><img src="https://badges.botsec.dev/github/license/aozora-kenzu/SplitConnect?logo=github&amp;logoColor=white" alt="License" /></a>
  <a href="https://github.com/aozora-kenzu/SplitConnect/releases"><img src="https://badges.botsec.dev/github/downloads/aozora-kenzu/SplitConnect/total?logo=github&amp;logoColor=white" alt="Total downloads" /></a>
  <img src="https://badges.botsec.dev/badge/Windows-10%2F11-0078D4" alt="Windows 10/11" />
  <img src="https://badges.botsec.dev/badge/.NET-10-512BD4?logo=dotnet&amp;logoColor=white" alt=".NET 10" />
  <img src="https://badges.botsec.dev/badge/Avalonia-12.2-3fb950?logo=avaloniaui&amp;logoColor=white" alt="Avalonia 12.2" />
</p>

<p>
  <a href="https://t.me/AozoraKZ"><img src="https://badges.botsec.dev/badge/Telegram-2CA5E0?logo=telegram&amp;logoColor=white" alt="Telegram" /></a>
  <a href="mailto:aozora@botsec.dev"><img src="https://badges.botsec.dev/badge/Email-D14836?logo=gmail&amp;logoColor=white" alt="Email" /></a>
  <a href="https://botsec.dev"><img src="https://badges.botsec.dev/badge/Website-58a6ff?logo=googlechrome&amp;logoColor=white" alt="Website" /></a>
</p>

<br />

<img src="docs/screenshots/main-workspace.png" alt="SplitConnect v1 Main Workspace" width="900" />

</div>

---

## Overview

**SplitConnect v1** is a portable Windows 10/11 desktop utility that lets you route specific applications through additional active network adapters — for example, letting your Windows default **Wi-Fi** handle everyday apps automatically while **Mozilla Firefox**, **Microsoft Edge**, or CLI developer tools run over **Wi-Fi 2**, **USB Tethering / RNDIS**, or a **VPN tunnel**.

Instead of relying on DLL injection, kernel drivers, or administrator elevation, SplitConnect runs pure C# dual-protocol local proxies (**SOCKS5** + **HTTP/HTTPS CONNECT**) whose outgoing TCP sockets and UDP/53 DNS lookups are bound strictly to the target adapter using Winsock **`IP_UNICAST_IF`** (`InterfaceIndex`) combined with `Socket.Bind`.

---

## Screenshots

| Main Workspace (`SplitConnect`) | Rule Editor (`Add / Edit Rule`) |
| :---: | :---: |
| <img src="docs/screenshots/main-workspace.png" alt="Main Workspace" /> | <img src="docs/screenshots/rule-editor.png" alt="Rule Editor" /> |
| **Settings (`Settings`)** | **About & Updates (`About`)** |
| <img src="docs/screenshots/settings.png" alt="Settings" /> | <img src="docs/screenshots/about.png" alt="About & Updates" /> |

---

## Highlights

- **Zero-Elevation Strict Interface Binding (`IP_UNICAST_IF` + `Socket.Bind`)**
  Runs as a standard user with zero DLL injection, zero kernel drivers, and zero third-party runtime dependencies in `SplitConnect.Core`. Applies Windows `IP_UNICAST_IF` (`InterfaceIndex`) on TCP and UDP sockets so traffic stays locked to the chosen adapter even when two routers share identical gateway subnets (e.g., `192.168.1.1`).
- **Default-Aware Master-Detail Adapter Navigation**
  Automatically detects the Windows default route (`GetBestInterface`), marks it with a `DEFAULT` badge, and turns each sidebar adapter card into a dedicated view — keep the OS default clean while assigning apps directly to additional adapters (`Wi-Fi 2`, USB Tethering, Ethernet, VPN).
- **Quick Adapter Switcher with Automatic App Restart**
  Switch any rule's network directly from the inline dropdown on its card; active proxies and running isolated target processes (tracked via PID and native `NtQueryInformationProcess`) automatically restart onto the new adapter.
- **Dual-Protocol Local Proxy & Bound DNS Resolver (RFC 1928 + RFC 1035)**
  Each route rule exposes a loopback endpoint supporting both SOCKS5 and HTTP/HTTPS CONNECT on a single port, paired with a pure C# UDP/53 bound DNS resolver with per-interface TTL caching to prevent DNS leaks.
- **One-Click Browser & CLI Launchers**
  - **Chromium Browsers (Edge, Chrome, Brave, Vivaldi):** Launches with `--proxy-server`, `--host-resolver-rules`, and isolated `--user-data-dir` inside `data/profiles/`.
  - **Mozilla Firefox:** Supports both **Main Profile** (auto-detects `installs.ini`/`profiles.ini`, manages a startup-safe local `/splitconnect.pac` block inside `user.js`, cleans up on stop) and **Isolated Profile** (`user.js` + `-no-remote -profile`), with WebRTC proxy-only and HTTP/3 disabled.
  - **CLI / Dev Tools:** Injects `HTTP_PROXY`, `HTTPS_PROXY`, `ALL_PROXY`, and `NO_PROXY` environment variables.
  - **Manual Proxy:** One-click copy for any app supporting SOCKS5 or HTTP proxy settings.
- **Wi-Fi SSID, Default Adapter Switching & Zed-Inspired GitHub Dark UI**
  Native `wlanapi.dll` SSID & signal strength badges, on-demand UAC **Set Default** / **Reset Auto Metric** buttons, native Windows System Tray integration, `ForceSmoothAnimations` toggle, custom frameless titlebar, collapsible Live Traffic Logs drawer, bundled `Ioskeley Mono` font and 38 Hugeicons SVGs, single-instance named mutex, window geometry restoration, and SHA-256 verified GitHub Releases self-update preserving `data/`.

---

## Supported Capabilities

| Category | Features |
| :--- | :--- |
| **Network Adapters** | Automatic Windows `DEFAULT` route detection (`GetBestInterface`), native Wi-Fi SSID & signal strength (`wlanapi.dll`), on-demand UAC **Set Default** / **Reset Auto Metric**, IPv4 `InterfaceIndex` tracking, real-time classification (`Wi-Fi`, `Ethernet`, `USB / Tethering`, `VPN / Tunnel`), compact master-detail sidebar navigation, detailed **Verify Public IP** diagnostics (`ip-api.com` geolocation, ISP/ASN, DNS, latency, and `Residential` / `VPN/DC` classification on each rule card) |
| **OpenVPN (`.ovpn`)** | Collapsible sidebar panel (collapsed by default), dual binary detection (system-installed OpenVPN + portable `data/tools/openvpn/` + custom path), 1-click in-app **Download Portable + Driver** (official OpenVPN `2.6.22` + Wintun `0.14.1`, SHA-256 verified, driver-only `TAP-Windows6` + `Wintun` setup, `TAP-Windows6` priority for UAC Admin / `topology net30` compatibility), **Split-Only Mode** (`route-metric 500`, ignores `redirect-gateway`/`block-outside-dns`), Windows DPAPI (`CurrentUser`) credential encryption with log redaction, loopback management socket monitoring & clean disconnect |
| **Local Proxy Engine** | Strict `IP_UNICAST_IF` + `Socket.Bind` outbound connections, loopback dual-protocol `SOCKS5` + `HTTP/HTTPS CONNECT` + `/splitconnect.pac`, TCP half-close drain, port collision detection, per-route active/total connection counts, TX/RX byte counters, automatic proxy restart on edit & quick adapter switch |
| **DNS Isolation** | Bound UDP/53 RFC 1035 resolver with `IP_UNICAST_IF`, strict sender IP/port verification, adapter DNS + fallback DNS + custom IPv4 override + DNS-aware TTL caching |
| **App Launching** | Registry-free browser detection, Chromium flags & isolated profiles in `data/profiles/`, Firefox **Main Profile** (startup-safe PAC `user.js` + cleanup) & **Isolated Profile** with WebRTC/HTTP3 hardening, CLI env proxy injection, PID & native command-line tracking for safe auto-restart |
| **Portable UX & Tray** | Portable `data/` state & corrupt-JSON backup warnings, Windows System Tray, `ForceSmoothAnimations` instant toggle, single-instance mutex, `window-state.json` restore, custom GitHub Dark modals, in-app toasts, daily logs, SHA-256 self-updater |

---

## Portable Setup & Directory Layout

Build locally or download `SplitConnect.exe` / `SplitConnect-v1.1.1-win-x64-portable.zip` from the [Releases](https://github.com/aozora-kenzu/SplitConnect/releases) page (verify checksum with `.sha256`), and place `SplitConnect.exe` in any writable folder.

All runtime files stay inside `data/` alongside `SplitConnect.exe`:

```text
SplitConnect/
├── SplitConnect.exe
└── data/
    ├── rules.json             # App routing rules & adapter bindings
    ├── vpn-profiles.json      # Imported OpenVPN profiles (DPAPI-encrypted creds)
    ├── settings.json          # Portable global & System Tray settings
    ├── window-state.json      # Saved size, position & Maximized state
    ├── profiles/              # Isolated portable Chromium/Firefox profiles
    ├── vpn/                   # Imported .ovpn files & temporary runtime files
    ├── tools/openvpn/         # Optional portable openvpn.exe + wintun.dll
    ├── logs/
    │   └── splitconnect-YYYY-MM-DD.log
    └── updates/               # Staged SHA-256 verified update packages
```

> **Note:** A single physical Wi-Fi card can usually join only one Wi-Fi network at a time. For simultaneous IndiHome + phone hotspot routing, connect the phone via **USB Tethering** (RNDIS) or use a second USB Wi-Fi adapter.

---

## Build, Test & Publish from Source

### Prerequisites
- Windows 10 / 11 (x64)
- .NET 10 SDK

### Quick Build & Test (`build.bat`)
Runs Release build, xUnit tests, and single-file publish to `dist\win-x64\SplitConnect.exe` with `.sha256`:
```bat
build.bat --no-pause
```

### Manual Commands
```powershell
dotnet test SplitConnect.slnx -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1
```

---

## Solution Architecture

```text
SplitConnect/
├── .github/workflows/         # Automated CI (ci.yml) & tag-triggered GitHub Releases (release.yml)
├── build.bat                  # One-click Release test + portable single-file build wrapper
├── src/
│   ├── SplitConnect.Core/     # Zero-dependency .NET 10 engine (Adapters, IP_UNICAST_IF, Bound DNS, Proxy, Launcher, Storage, Updater)
│   └── SplitConnect.App/      # Avalonia UI 12 MVVM desktop client, System Tray, GitHub Dark theme, Ioskeley Mono & 38 Hugeicons SVGs
├── tests/
│   └── SplitConnect.Core.Tests/ # Offline xUnit suite (53 tests)
└── scripts/
    ├── generate-icon.ps1      # Programmatic multi-size favicon.ico & appicon.png generator
    └── publish.ps1            # Single-file win-x64 release publisher + SHA-256 generator
```

---

## Support & Links

- **Developer:** Aozora Kenzu
- **Organization:** AKZ Team
- **Email:** [aozora@botsec.dev](mailto:aozora@botsec.dev)
- **Website:** [https://botsec.dev](https://botsec.dev)
- **Telegram:** [@AozoraKZ](https://t.me/AozoraKZ)
- **Repository:** [aozora-kenzu/SplitConnect](https://github.com/aozora-kenzu/SplitConnect)

---

## License

This project is licensed under the **MIT License** — see the [LICENSE](LICENSE) file for details.
