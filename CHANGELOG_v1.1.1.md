# SplitConnect v1.1.1

Release Date: 2026-12-20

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
