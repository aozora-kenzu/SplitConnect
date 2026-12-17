# Changelog

All notable changes to **SplitConnect** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.1.0] - 2026-12-18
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

## [1.0.0] - 2026-12-17
Initial portable release for per-app network adapter split routing.

### Added
- Zero-dependency .NET 10 core engine (`SplitConnect.Core`) for per-application network interface binding using `Socket.Bind` without DLL injection or administrator elevation.
- Dual-protocol local proxy server (`LocalProxyServer`) supporting both SOCKS5 (RFC 1928) and HTTP/HTTPS CONNECT on a single loopback port per rule with automatic protocol detection and TX/RX counters.
- Pure C# RFC 1035 `BoundDnsResolver` that binds UDP port 53 queries directly to the target adapter's local IPv4 address with TTL caching to prevent DNS leaks.
- Real-time `NetworkAdapterService` detection and classification for Wi-Fi, Ethernet, USB Tethering/RNDIS, and VPN adapters with fallback matching by adapter name.
- Built-in `ProxyManagerService` for multi-rule orchestration, port conflict detection, and per-adapter connectivity & public IP verification.
- One-click `AppLauncherService` and registry-free `BrowserDetector` supporting Chromium browsers (`--proxy-server`, `--host-resolver-rules`, isolated `--user-data-dir`), Mozilla Firefox (auto-generated `user.js` with `network.proxy.socks_remote_dns = true` and `network.trr.mode = 5`), CLI/Dev tools (`HTTP_PROXY`/`HTTPS_PROXY`/`ALL_PROXY`), and manual proxy copy endpoints.
- Portable desktop UI (`SplitConnect.App`) built with Avalonia UI 12 and CommunityToolkit.Mvvm in a Zed-inspired GitHub Dark dock layout with embedded `Ioskeley Mono` typography, 38 Hugeicons SVG assets, programmatic multi-size app icons, single-instance named mutex, and persisted `data/window-state.json` geometry.
- Custom GitHub Dark modals (`RuleEditorDialog`, `SettingsDialog`, `AboutDialog`, `ConfirmDialog`), in-app toast notifications, collapsible Live Traffic Logs panel, daily file logs in `data/logs/`, and SHA-256 verified GitHub Releases self-updater that preserves `data/`.
- Automated xUnit test suite (`SplitConnect.Core.Tests`) covering DNS packet encoding/parsing, end-to-end loopback SOCKS5/HTTP CONNECT proxying, launcher args/`user.js`, atomic JSON storage, adapter classification, and release/SemVer parsing.
