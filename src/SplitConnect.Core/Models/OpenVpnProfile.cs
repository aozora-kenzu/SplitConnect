namespace SplitConnect.Core.Models;

/// <summary>
/// Status runtime koneksi tunnel OpenVPN.
/// </summary>
public enum OpenVpnConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Disconnecting,
    Error
}

/// <summary>
/// Sumber binary openvpn.exe yang ditemukan SplitConnect.
/// </summary>
public enum OpenVpnBinarySource
{
    NotFound,
    PortableTools,
    SystemInstalled,
    CustomPath
}

/// <summary>
/// Informasi binary openvpn.exe dan kesiapan driver Wintun / Interactive Service.
/// </summary>
public sealed record OpenVpnBinaryInfo(
    string ExecutablePath,
    OpenVpnBinarySource Source,
    bool HasWintunDll,
    bool HasInteractiveService,
    bool HasTapWindowsDriver = false,
    bool HasWintunDriver = false,
    bool HasDcoDriver = false)
{
    public bool IsAvailable =>
        !string.IsNullOrWhiteSpace(ExecutablePath) && Source != OpenVpnBinarySource.NotFound;

    public bool HasAnyVirtualDriver =>
        HasTapWindowsDriver || HasWintunDriver || HasDcoDriver;

    public bool IsFullyReady =>
        IsAvailable && HasAnyVirtualDriver;

    public string DriverSummary
    {
        get
        {
            var list = new List<string>(3);
            if (HasTapWindowsDriver) list.Add("TAP");
            if (HasWintunDriver) list.Add("Wintun");
            if (HasDcoDriver) list.Add("DCO");
            return list.Count > 0 ? string.Join(" + ", list) : "Driver missing";
        }
    }

    public string SourceLabel => Source switch
    {
        OpenVpnBinarySource.CustomPath => "Custom",
        OpenVpnBinarySource.PortableTools => "Portable",
        OpenVpnBinarySource.SystemInstalled => "System",
        _ => "Not Found"
    };
}

/// <summary>
/// Metadata hasil parsing file konfigurasi .ovpn.
/// </summary>
public sealed record OvpnMetadata(
    string RemoteHost,
    int RemotePort,
    string Protocol,
    bool RequiresAuthUserPass,
    string DeviceType);

/// <summary>
/// Definisi profil OpenVPN portable yang disimpan di data/vpn-profiles.json.
/// Password selalu disimpan dalam bentuk ciphertext Windows DPAPI (CurrentUser).
/// </summary>
public sealed class OpenVpnProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = string.Empty;
    public string OvpnFileName { get; set; } = string.Empty;
    public string RemoteHost { get; set; } = string.Empty;
    public int RemotePort { get; set; } = 1194;
    public string Protocol { get; set; } = "udp";
    public bool RequiresAuthUserPass { get; set; }
    public string Username { get; set; } = string.Empty;
    public string ProtectedPassword { get; set; } = string.Empty;
    public bool SplitOnlyMode { get; set; } = true;
    public int SplitRouteMetric { get; set; } = 500;
    public bool UseWintun { get; set; }
    public string ExtraOpenVpnArgs { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;

    public OpenVpnProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        OvpnFileName = OvpnFileName,
        RemoteHost = RemoteHost,
        RemotePort = RemotePort,
        Protocol = Protocol,
        RequiresAuthUserPass = RequiresAuthUserPass,
        Username = Username,
        ProtectedPassword = ProtectedPassword,
        SplitOnlyMode = SplitOnlyMode,
        SplitRouteMetric = SplitRouteMetric,
        UseWintun = UseWintun,
        ExtraOpenVpnArgs = ExtraOpenVpnArgs,
        Notes = Notes
    };
}

/// <summary>
/// Status runtime terkini dari satu profil OpenVPN.
/// </summary>
public sealed record OpenVpnRuntimeStatus
{
    public required string ProfileId { get; init; }
    public OpenVpnConnectionState State { get; init; } = OpenVpnConnectionState.Disconnected;
    public int? ProcessId { get; init; }
    public string AssignedIPv4 { get; init; } = string.Empty;
    public string RemoteIPv4 { get; init; } = string.Empty;
    public string LastError { get; init; } = string.Empty;
    public DateTimeOffset? ConnectedAtUtc { get; init; }
}
