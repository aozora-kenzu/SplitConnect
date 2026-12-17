namespace SplitConnect.Core.Models;

/// <summary>
/// Mode integrasi aplikasi target dengan proxy lokal SplitConnect.
/// </summary>
public enum AppLaunchMode
{
    /// <summary>
    /// Browser berbasis Chromium (Edge, Chrome, Brave, Vivaldi) via argumen --proxy-server.
    /// </summary>
    ChromiumBrowser,

    /// <summary>
    /// Mozilla Firefox via profil terisolasi yang memuat user.js (SOCKS5 + remote DNS).
    /// </summary>
    FirefoxBrowser,

    /// <summary>
    /// Aplikasi CLI / Electron / Dev Tools via variabel lingkungan HTTP_PROXY/HTTPS_PROXY/ALL_PROXY.
    /// </summary>
    CliEnvironment,

    /// <summary>
    /// Aplikasi eksternal yang disetel proxy-nya secara manual menggunakan 127.0.0.1:port.
    /// </summary>
    ManualProxy
}

/// <summary>
/// Definisi aturan pemisahan koneksi untuk satu aplikasi target.
/// </summary>
public sealed class AppRouteRule
{
    public const string LoopbackAddress = "127.0.0.1";
    private const string HttpScheme = "http";
    private const string Socks5Scheme = "socks5";

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = string.Empty;
    public AppLaunchMode LaunchMode { get; set; } = AppLaunchMode.ChromiumBrowser;
    public string ExecutablePath { get; set; } = string.Empty;
    public string ExtraArguments { get; set; } = string.Empty;

    /// <summary>
    /// ID unik adapter jaringan target dari NetworkInterface.Id.
    /// </summary>
    public string AdapterId { get; set; } = string.Empty;

    /// <summary>
    /// Nama adapter cadangan untuk pencocokan ulang jika ID berubah setelah colok-cabut USB.
    /// </summary>
    public string AdapterName { get; set; } = string.Empty;

    /// <summary>
    /// Port lokal loopback (127.0.0.1) untuk proxy SOCKS5 + HTTP CONNECT rule ini.
    /// </summary>
    public int LocalPort { get; set; } = 10801;

    /// <summary>
    /// Menjalankan browser pada profil portable terisolasi di data/profiles/ agar tidak bentrok dengan instance lain.
    /// </summary>
    public bool UseIsolatedProfile { get; set; } = true;

    /// <summary>
    /// Nama folder profil di bawah data/profiles/ (otomatis dibuat dari nama rule bila kosong).
    /// </summary>
    public string ProfileFolderName { get; set; } = string.Empty;

    /// <summary>
    /// Mengaktifkan resolusi DNS terikat (bound UDP/53) ke IP adapter target untuk mencegah DNS leak.
    /// </summary>
    public bool UseBoundDns { get; set; } = true;

    /// <summary>
    /// Server DNS khusus opsional (kosongkan untuk memakai DNS milik adapter atau fallback 1.1.1.1).
    /// </summary>
    public string CustomDnsServer { get; set; } = string.Empty;

    /// <summary>
    /// Otomatis menyalakan proxy rule ini saat SplitConnect dibuka.
    /// </summary>
    public bool AutoStartProxy { get; set; }

    public string Notes { get; set; } = string.Empty;

    public string Socks5Endpoint => $"{Socks5Scheme}://{LoopbackAddress}:{LocalPort}";
    public string HttpEndpoint => $"{HttpScheme}://{LoopbackAddress}:{LocalPort}";
    public string HostPort => $"{LoopbackAddress}:{LocalPort}";

    /// <summary>
    /// Membuat salinan dalam (deep clone) untuk kebutuhan edit form tanpa memodifikasi state aktif.
    /// </summary>
    public AppRouteRule Clone() => new()
    {
        Id = Id,
        Name = Name,
        LaunchMode = LaunchMode,
        ExecutablePath = ExecutablePath,
        ExtraArguments = ExtraArguments,
        AdapterId = AdapterId,
        AdapterName = AdapterName,
        LocalPort = LocalPort,
        UseIsolatedProfile = UseIsolatedProfile,
        ProfileFolderName = ProfileFolderName,
        UseBoundDns = UseBoundDns,
        CustomDnsServer = CustomDnsServer,
        AutoStartProxy = AutoStartProxy,
        Notes = Notes
    };
}
