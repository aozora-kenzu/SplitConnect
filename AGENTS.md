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
  - `Networking/` — `NetworkAdapterService` (deteksi adapter, `GetBestInterface`, SSID & sinyal Wi-Fi lewat `wlanapi.dll`, serta switch default adapter/reset metric on-demand), `BoundDnsResolver` (UDP/53 terikat ke IP lokal adapter dengan verifikasi sender & cache key per-DNS), `BoundSocketFactory` (`Socket.Bind` + `IP_UNICAST_IF`), `LocalProxyServer` (dual-protocol SOCKS5 RFC 1928 + HTTP/HTTPS CONNECT + endpoint `/splitconnect.pac` pada satu port lokal), `ProxyManagerService` (orkestrasi multi-rule + uji konektivitas & Public IP per adapter).
  - `Launching/` — `BrowserDetector` (tanpa baca Registry), `FirefoxProfileManager` (deteksi `installs.ini`/`profiles.ini` & blok `user.js` terkelola dengan cleanup aman), `AppLauncherService` (Chromium `--proxy-server` + `--host-resolver-rules` + isolated profile, Firefox Isolated Profile atau Main Profile via local PAC, CLI env `HTTP_PROXY`/`HTTPS_PROXY`/`ALL_PROXY`).
  - `Security/` — `DpapiSecretProtector` (enkripsi kredensial lokal Windows DPAPI `CurrentUser` + redaksi log otomatis).
  - `Vpn/` — `OpenVpnService` (deteksi binary `openvpn.exe` custom/portable/system, import `.ovpn`, mode **Split-Only** `route-metric 500`, monitoring & disconnect lewat socket management loopback).
  - `Storage/` — `PortablePaths` (`data/` di sebelah `.exe`), `JsonStorageService` (atomic write + backup `.corrupt-*.bak` & event warning saat JSON rusak), `FileLogSink`.
  - `Updates/` — `GitHubUpdateService` (GitHub Releases API, verifikasi `.sha256`, skrip replace-and-restart aman tanpa menyentuh `data/`).
- `src/SplitConnect.App`: Avalonia UI 12 + CommunityToolkit.Mvvm, tema ketat GitHub Dark gaya Zed.dev, `ForceSmoothAnimations` (default `true`, instan tanpa restart), font `IoskeleyMono`, ikon SVG Hugeicons ter-embed (`AvaloniaResource`), single-instance named mutex, custom frameless titlebar, in-app toast & custom modal.
- `tests/SplitConnect.Core.Tests`: xUnit test suite untuk DNS packet/parser/sender/cache key, SOCKS5 & HTTP proxy + PAC + TCP half-close end-to-end dengan loopback mock connector, launcher args/`user.js`/Main Profile filter, atomic storage & corrupt backup, adapter matching/SSID/metric commands, dan SemVer/updater.

## 3. Penyimpanan Portable (`data/`)
Seluruh state SplitConnect ditulis di `<AppDir>/data/` (zero Registry):
- `data/rules.json` — daftar rule routing aplikasi.
- `data/vpn-profiles.json` — daftar profil OpenVPN (`.ovpn`) dengan password terenkripsi DPAPI.
- `data/settings.json` — konfigurasi global aplikasi (termasuk `ForceSmoothAnimations`, path OpenVPN custom, dan opsi System Tray).
- `data/window-state.json` — posisi, ukuran, dan status `Maximized`.
- `data/profiles/<profile>/` — profil browser terisolasi (Chromium `--user-data-dir` & Firefox `-profile` dengan `user.js`).
- `data/vpn/` — file `.ovpn` hasil import dan file runtime sementara (otomatis dibersihkan).
- `data/tools/openvpn/` — lokasi opsional binary `openvpn.exe` + `wintun.dll` portable.
- `data/logs/splitconnect-YYYY-MM-DD.log` — file log harian.
- `data/updates/` — cache unduhan & skrip update sementara.

## 4. Override terhadap `AGENTS.md` Global
- **UAC On-Demand (Default Adapter Switching & OpenVPN):** Aplikasi tetap berjalan sebagai user standar tanpa `requireAdministrator`. Elevasi (`Verb = "runas"`) hanya dipicu saat pengguna menekan tombol **Set Default**, **Reset Auto Metric** (`netsh`), atau **Connect** pada profil OpenVPN (`openvpn.exe` membuat virtual adapter & rute).
- **Firefox Main Profile (`%APPDATA%`):** Seluruh state SplitConnect tetap 100% di `data/`. Khusus mode Firefox **Main Profile** (`UseIsolatedProfile = false`), `FirefoxProfileManager` menyisipkan blok terkelola pada `%APPDATA%\Mozilla\Firefox\Profiles\<profil>\user.js` (dan membersihkannya kembali dari `user.js`/`prefs.js` saat proxy dihentikan) agar Firefox utama langsung ter-route tanpa konfigurasi manual.
