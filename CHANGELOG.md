# Changelog

All notable changes to **SplitConnect** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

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
