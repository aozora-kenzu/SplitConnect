# SplitConnect v1.1.0

Release Date: 2026-12-18

Strict IP_UNICAST_IF binding, master-detail adapters, quick switch & tray.

### Added
- Strict Windows interface binding via Winsock `IP_UNICAST_IF` (option `31` in network byte order) using each adapter's IPv4 `InterfaceIndex` across outbound TCP proxy sockets, UDP/53 bound DNS queries, and connectivity/Public IP tests — preventing route metric fallback when multiple routers share identical gateway subnets (e.g., `192.168.1.1`).
- Automatic Windows default network detection via `iphlpapi.dll` (`GetBestInterface`), tagging the OS default interface with a `DEFAULT` badge and sorting it first in the sidebar.
- Default-aware master-detail adapter navigation: clicking any adapter card in the sidebar opens its dedicated view — the Windows Default adapter shows automatic OS routing status, additional network shortcuts, offline-rule alerts, and optional rule pinning, while additional adapters (`Wi-Fi 2`, USB Tethering, Ethernet, VPN) provide clean per-adapter app management and pre-targeted **Add App** creation.
- Quick network adapter dropdown directly on every rule card (between **Launch App** and **Copy Proxy**) with automatic proxy restart and safe isolated target application restart when switching adapters while active, powered by PID tracking and native `NtQueryInformationProcess` command-line inspection.
- Native Avalonia Windows System Tray (`TrayIcon` + `NativeMenu`) with dynamic active-route tooltip/status, global **Start All Routes** / **Stop All Routes**, single-instance restore from tray, clean icon disposal on exit/self-update, and three configurable options in **Settings** (`EnableSystemTray`, `MinimizeToTrayOnClose`, `StartMinimizedToTray`).
- Additional xUnit tests covering `IP_UNICAST_IF` encoding and Windows socket binding, `AppLauncherService` process tracking/stopping, default adapter detection, empty initial rules, and System Tray settings persistence (22 tests total).

### Changed
- Fresh installations without an existing `data/rules.json` now start with an empty rule list instead of pre-populating starter rules bound to the Windows default network.
- Workspace toolbar **Start All** and **Stop All** actions now scope to the currently selected adapter page, while System Tray menu actions control all routes globally.
