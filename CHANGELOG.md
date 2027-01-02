# Changelog

All notable changes to **SplitConnect** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.1.3] - 2027-01-02
Rule edit restarts, duplicate port guard & OpenVPN driver/state fixes.

### Added
- Added regression xUnit tests in `AppLauncherAndStorageTests`, `LocalProxyServerTests`, and `OpenVpnServiceTests` covering `AppRouteRule.EvaluateEditImpact`, `ProxyManagerService.FindDuplicatePortRule`, OpenVPN `UseWintun = false` driver selection, and early OpenVPN startup failure state transitions (60 tests total).

### Fixed
- Centralized active rule edit impact evaluation (`AppRouteRule.EvaluateEditImpact`) so editing `ExecutablePath`, `ProfileFolderName`, `ExtraArguments`, `UseBoundDns` (browser mode), `LocalPort`, `UseIsolatedProfile`, or `LaunchMode` reliably restarts affected running apps (and cleans up the previous Firefox Main Profile when profile/executable changes) without restarting the proxy when proxy settings are unchanged.
- Added duplicate local port validation (`ProxyManagerService.FindDuplicatePortRule`) in `RuleEditorDialog` and `MainWindowViewModel` so two rules cannot be saved with the same loopback port.
- Updated `OpenVpnService.ResolveEffectiveWindowsDriver` to honor `profile.UseWintun` when `TAP-Windows6` is unavailable instead of unconditionally falling back to Wintun.
- Fixed OpenVPN early startup failure handling (`OpenVpnService` & `MainWindowViewModel`) so failed launches immediately transition status to `Error` (preventing stale `Disconnect` button states), log TAP retry failures, reset orphaned active states on disconnect, and avoid duplicate error toasts.

## [1.1.2] - 2026-12-21
Exclusive proxy port binding & serialized start/stop lifecycle.

### Added
- Added 4 regression xUnit tests in `LocalProxyServerTests` covering duplicate listener port conflict (`SocketError.AddressAlreadyInUse`), rejection of externally occupied loopback ports, concurrent `StartRuleAsync` port-sharing races, and same-rule restart on the same port (57 tests total).

### Fixed
- Removed `SocketOptionName.ReuseAddress` and enabled `ExclusiveAddressUse` on Windows in `LocalProxyServer.Start()` so two listeners (internal or external processes) cannot silently share the same loopback port, with clean listener/CTS disposal on bind failure.
- Serialized `StartRuleAsync`, `StopRuleAsync`, and `StopAllAsync` in `ProxyManagerService` using a `SemaphoreSlim` (invoking `RuleRunningStateChanged` outside the lock and guarding `DisposeAsync` against double-disposal) to eliminate concurrent-start port race conditions.

## [1.1.1] - 2026-12-20
Firefox Main Profile, OpenVPN Split-Only Manager, Wi-Fi SSID & detailed IP.

### Added
- Integrated **OpenVPN (`.ovpn`) Manager** (`OpenVpnService`) supporting auto-detected system OpenVPN, portable binaries inside `data/tools/openvpn/`, or a custom executable path configured in **Settings**.
- One-click **In-App Portable OpenVPN Downloader** (`OpenVpnPortableDownloader`) in the sidebar, OpenVPN Import modal, and **Settings**, fetching official OpenVPN `2.6.22-I001` (`amd64.msi`) and Wintun `0.14.1` (`wintun.dll`) with SHA-256 verification, zero-bloat `msiexec /a` binary extraction into `data/tools/openvpn/`, and 1-click driver-only virtual adapter setup (`Drivers.TAPWindows6` + `Drivers.Wintun`).
- Automatic Windows virtual adapter driver detection (`TAP-Windows6`, `Wintun`, `ovpn-dco`) and automatic `topology net30` → `TAP-Windows6` fallback on OpenVPN connect.
- **Split-Only VPN Mode** (default) that ignores `redirect-gateway`/`block-outside-dns` and injects `route-metric 500`, keeping the Windows default network intact while routing only assigned SplitConnect apps through the VPN adapter.
- Windows **DPAPI (`CurrentUser`)** credential encryption (`DpapiSecretProtector`) with automatic secret redaction in UI/file logs and immediate cleanup of temporary auth files after connect/disconnect.
- Automatic **Firefox Main Profile** routing via `FirefoxProfileManager` (prioritizes `installs.ini` / `[Install*]` over legacy `profiles.ini` defaults), injecting a marked startup-safe local PAC block (`http://127.0.0.1:<port>/splitconnect.pac`) with WebRTC proxy-only and HTTP/3 disabled, and automatically cleaning `user.js`/`prefs.js` when stopped.
- Local `GET/HEAD /splitconnect.pac` endpoint in `LocalProxyServer` returning strict `SOCKS5 127.0.0.1:<port>` routing (bypassing loopback hosts).
- Connected Wi-Fi SSID and signal strength display via native `wlanapi.dll` (`Encoding.UTF8` decoding) across the sidebar, adapter headers, and rule dropdown labels.
- On-demand UAC **Set Default** and **Reset Auto Metric** actions in `NetworkAdapterService` and the main workspace UI to promote any additional active adapter to Windows Default (`metric=5`) or restore automatic IPv4 metrics.
- Persistent `ForceSmoothAnimations` setting (default `true`, applied instantly without restart) in **Settings** (`APPEARANCE & ANIMATIONS`) with Avalonia hover/border/opacity transitions.
- Detailed **Verify Public IP** diagnostics (`ProxyManagerService.TestAdapterConnectivityAsync`) over the bound adapter socket via `ip-api.com` (with `api.ipify.org` fallback), displaying public IP, city/country, ISP/ASN, active DNS, latency, and `Residential` vs `VPN/DC` classification badge in the bottom-right footer of each rule card.
- Automated xUnit test coverage expanded to 53 tests covering OpenVPN config/driver/split-only generation, DPAPI encryption & log redaction, Firefox `installs.ini`/`user.js` & Main Profile process filtering, DNS sender/cache key checks, proxy half-close & host:port parsing, and corrupt JSON recovery.

### Changed
- Made the sidebar **OpenVPN (`.ovpn`)** panel collapsible and collapsed by default (`AppSettings.VpnPanelExpanded = false`) with active-tunnel indicator badge, and tightened Network Adapter sidebar cards into a compact layout so multiple adapters remain visible without scrolling.
- Prioritized `TAP-Windows6` driver over `Wintun` when running OpenVPN under standard UAC Admin elevation (and for `topology net30` profiles) to avoid Wintun `SYSTEM`-service privilege errors.
- Removed redundant tooltips from labeled buttons and sidebar cards in `MainWindow.axaml`, keeping tooltips only on icon-only buttons and controls requiring extra context (quick switcher / UAC actions).
- Improved `MainWindow` rule editing (`AddOrUpdateRuleAsync`) to automatically restart active proxies (and target apps when the port/profile/mode changes) instead of leaving stale listeners running.
- Hardened Firefox `user.js` templates (both isolated and main profile) with `media.peerconnection.ice.proxy_only_if_behind_proxy = true` and `network.http.http3.enabled = false`.
- Prevented `-no-remote` duplicate-instance conflicts when clicking **Launch App** on an already running isolated Firefox rule, and automatically restarted an already open Firefox Main Profile to apply routing.

### Fixed
- Fixed `OpenVpnService` management log monitoring to allow `FileShare.ReadWrite` and wait briefly for OpenVPN's log flush on abrupt process exit so exact error lines surface reliably in Live Traffic Logs.
- Fixed `SetDefaultAdapterAsync` falsely reporting success when `netsh` commands chained with `&` failed or Windows default route did not change (`&&` chaining, strict `exitCode == 0`, and verified `GetDefaultIPv4InterfaceIndex()` polling).
- Fixed Firefox Main Profile process filtering so `-profile`/`--profile`, `-P <name>`, and `-ProfileManager` instances targeting other profiles are never stopped accidentally.
- Fixed TCP half-close truncation in `LocalProxyServer.RelayBidirectionalAsync` / `PumpAsync` by propagating send-side shutdown and allowing the peer direction to drain cleanly.
- Fixed `BoundDnsResolver` cache keys to include the resolved DNS candidate list so custom/adapter DNS changes take effect immediately without waiting for TTL expiration.
- Fixed `BoundDnsResolver` UDP receives to verify the sender endpoint (`dnsServerIp:53`) and matching transaction ID before accepting a DNS response.
- Fixed `LocalProxyServer.TryParseHostPort` to reject malformed port suffixes (e.g., `example.com:notaport`) and properly handle bracketed IPv6 hosts.
- Fixed `RuleEditorDialog` and `SettingsDialog` DNS validation to accept only non-loopback IPv4 addresses matching the resolver.
- Fixed `JsonStorageService` silent fallback on corrupt JSON by backing up the corrupt file (`*.corrupt-*.bak`) and emitting a `StorageWarning` surfaced in Live Logs and toast notifications.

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
