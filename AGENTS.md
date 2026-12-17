# AGENTS.md — SplitConnect

Spesifikasi dan panduan khusus proyek **SplitConnect** (override/melengkapi aturan global `C:\EnvStackUI\www\apps_build\AGENTS.md`).

## 1. Identitas & Domain Aplikasi
- **Nama Aplikasi / Repo:** `SplitConnect` (`aozora-kenzu/SplitConnect`)
- **Versi Awal:** `1.0.0`
- **Fungsi Utama:** Aplikasi desktop Windows 10/11 portable 100% untuk memisahkan rute koneksi internet per aplikasi ke antarmuka jaringan (*network adapter*) berbeda (misalnya Microsoft Edge lewat Wi-Fi IndiHome dan Mozilla Firefox lewat USB/Wi-Fi Tethering) menggunakan **Local Proxy Router (SOCKS5 + HTTP CONNECT) + Socket Binding (`Socket.Bind`) + Bound DNS Resolver**.
- **Privileges:** Berjalan sebagai user standar (**tanpa `requireAdministrator`**, tanpa DLL injection, tanpa driver kernel).

## 2. Arsitektur Solusi
- `src/SplitConnect.Core`: Pure C# / .NET 10 (*zero third-party runtime dependencies*). Memuat:
  - `Models/` — model adapter, rule routing, statistik runtime, log trafik, pengaturan, state jendela, hasil uji konektivitas, dan metadata update.
  - `Networking/` — `NetworkAdapterService`, `BoundDnsResolver` (UDP/53 terikat ke IP lokal adapter), `BoundSocketFactory` (`Socket.Bind`), `LocalProxyServer` (dual-protocol SOCKS5 RFC 1928 + HTTP/HTTPS CONNECT pada satu port lokal), `ProxyManagerService` (orkestrasi multi-rule + uji konektivitas & Public IP per adapter).
  - `Launching/` — `BrowserDetector` (tanpa baca Registry), `AppLauncherService` (Chromium `--proxy-server` + `--host-resolver-rules` + isolated profile, Firefox auto-`user.js` + `-no-remote -profile`, CLI env `HTTP_PROXY`/`HTTPS_PROXY`/`ALL_PROXY`).
  - `Storage/` — `PortablePaths` (`data/` di sebelah `.exe`), `JsonStorageService` (atomic write), `FileLogSink`.
  - `Updates/` — `GitHubUpdateService` (GitHub Releases API, verifikasi `.sha256`, skrip replace-and-restart aman tanpa menyentuh `data/`).
- `src/SplitConnect.App`: Avalonia UI 12 + CommunityToolkit.Mvvm, tema ketat GitHub Dark gaya Zed.dev, font `IoskeleyMono`, ikon SVG Hugeicons ter-embed (`AvaloniaResource`), single-instance named mutex, custom frameless titlebar, in-app toast & custom modal.
- `tests/SplitConnect.Core.Tests`: xUnit test suite untuk DNS packet/parser, SOCKS5 & HTTP proxy end-to-end dengan loopback mock connector, launcher args/`user.js`, atomic storage, adapter matching, dan SemVer/updater.

## 3. Penyimpanan Portable (`data/`)
Seluruh state ditulis di `<AppDir>/data/` (zero Registry, zero `%AppData%`):
- `data/rules.json` — daftar rule routing aplikasi.
- `data/settings.json` — konfigurasi global aplikasi.
- `data/window-state.json` — posisi, ukuran, dan status `Maximized`.
- `data/profiles/<profile>/` — profil browser terisolasi (Chromium `--user-data-dir` & Firefox `-profile` dengan `user.js`).
- `data/logs/splitconnect-YYYY-MM-DD.log` — file log harian.
- `data/updates/` — cache unduhan & skrip update sementara.
