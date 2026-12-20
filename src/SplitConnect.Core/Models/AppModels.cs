namespace SplitConnect.Core.Models;

/// <summary>
/// Tingkat keparahan log untuk pewarnaan semantik GitHub Dark di panel Live Logs.
/// </summary>
public enum LogLevelKind
{
    Info,
    Success,
    Warning,
    Error,
    Traffic
}

/// <summary>
/// Entri log aktivitas sistem maupun trafik proxy secara real-time.
/// </summary>
public sealed record TrafficLogEntry
{
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public LogLevelKind Level { get; init; } = LogLevelKind.Info;
    public string Protocol { get; init; } = "SYS";
    public string RuleName { get; init; } = string.Empty;
    public string AdapterName { get; init; } = string.Empty;
    public string TargetHost { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;

    public string FormattedLine =>
        $"[{TimestampUtc.ToLocalTime():HH:mm:ss}] [{Protocol}]" +
        (string.IsNullOrWhiteSpace(RuleName) ? string.Empty : $" [{RuleName}]") +
        $" {Message}";
}

/// <summary>
/// Pengaturan global aplikasi yang disimpan di data/settings.json.
/// </summary>
public sealed class AppSettings
{
    public bool AutoCheckUpdatesOnStartup { get; set; } = true;
    public bool StartAutoStartRulesOnLaunch { get; set; } = true;
    public bool EnableSystemTray { get; set; } = true;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool StartMinimizedToTray { get; set; }
    public bool ForceSmoothAnimations { get; set; } = true;
    public string DefaultFallbackDns { get; set; } = "1.1.1.1";
    public string CustomOpenVpnExecutablePath { get; set; } = string.Empty;
    public int MaxLiveLogEntries { get; set; } = 500;
    public bool WriteFileLogs { get; set; } = true;
    public bool LogIndividualConnections { get; set; } = true;
    public bool SidebarCollapsed { get; set; }
    public bool LogPanelExpanded { get; set; } = true;
    public bool VpnPanelExpanded { get; set; }
    public double LogPanelHeight { get; set; } = 190;
    public int ConnectTimeoutMs { get; set; } = 10000;
}

/// <summary>
/// Posisi, ukuran, dan status Maximized jendela utama di data/window-state.json.
/// </summary>
public sealed class WindowStateModel
{
    public int X { get; set; } = 100;
    public int Y { get; set; } = 80;
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 800;
    public bool IsMaximized { get; set; }
}

/// <summary>
/// Hasil pengujian konektivitas dan IP publik melalui adapter yang di-bind.
/// </summary>
public sealed record ConnectivityTestResult
{
    public bool Success { get; init; }
    public string AdapterName { get; init; } = string.Empty;
    public string LocalBindIp { get; init; } = string.Empty;
    public string DnsServerUsed { get; init; } = string.Empty;
    public string ResolvedTargetIp { get; init; } = string.Empty;
    public string PublicIp { get; init; } = string.Empty;
    public string Country { get; init; } = string.Empty;
    public string CountryCode { get; init; } = string.Empty;
    public string City { get; init; } = string.Empty;
    public string Isp { get; init; } = string.Empty;
    public string Asn { get; init; } = string.Empty;
    public bool? IsProxyOrHosting { get; init; }
    public long LatencyMs { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;
    public DateTimeOffset TestedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public string LocationSummary
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(City) && !string.IsNullOrWhiteSpace(CountryCode))
            {
                return $"{City}, {CountryCode}";
            }
            if (!string.IsNullOrWhiteSpace(Country))
            {
                return Country;
            }
            return CountryCode;
        }
    }
}

/// <summary>
/// Informasi pembaruan rilis terbaru dari GitHub Releases.
/// </summary>
public sealed record UpdateCheckResult
{
    public string CurrentVersion { get; init; } = "1.0.0";
    public string LatestVersion { get; init; } = string.Empty;
    public bool IsUpdateAvailable { get; init; }
    public string ReleaseName { get; init; } = string.Empty;
    public string ReleaseNotes { get; init; } = string.Empty;
    public string ReleasePageUrl { get; init; } = string.Empty;
    public string ExeDownloadUrl { get; init; } = string.Empty;
    public string Sha256DownloadUrl { get; init; } = string.Empty;
    public DateTimeOffset? PublishedAt { get; init; }
    public string ErrorMessage { get; init; } = string.Empty;
}
