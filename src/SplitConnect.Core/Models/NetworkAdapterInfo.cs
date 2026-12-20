namespace SplitConnect.Core.Models;

/// <summary>
/// Kategori antarmuka jaringan untuk tampilan ikon dan pengelompokan adapter.
/// </summary>
public enum AdapterKind
{
    WiFi,
    Ethernet,
    UsbTethering,
    Vpn,
    Other
}

/// <summary>
/// Informasi ringkas satu antarmuka jaringan (network adapter) pada Windows.
/// </summary>
public sealed record NetworkAdapterInfo
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public AdapterKind Kind { get; init; } = AdapterKind.Other;
    public bool IsUp { get; init; }
    public string IPv4Address { get; init; } = string.Empty;
    public string SubnetMask { get; init; } = string.Empty;
    public string GatewayAddress { get; init; } = string.Empty;
    public IReadOnlyList<string> DnsServers { get; init; } = Array.Empty<string>();
    public long SpeedMbps { get; init; }
    public string MacAddress { get; init; } = string.Empty;
    public int InterfaceIndex { get; init; }
    public bool IsDefault { get; init; }
    public string WifiSsid { get; init; } = string.Empty;
    public int WifiSignalPercent { get; init; } = -1;
    public bool HasGateway => !string.IsNullOrWhiteSpace(GatewayAddress);
    public bool HasIPv4 => !string.IsNullOrWhiteSpace(IPv4Address);
    public bool HasWifiSsid => !string.IsNullOrWhiteSpace(WifiSsid);

    /// <summary>
    /// Label ringkas yang mudah dibaca pada dropdown atau sidebar UI.
    /// </summary>
    public string DisplayLabel
    {
        get
        {
            if (HasWifiSsid && HasIPv4)
            {
                return $"{Name} · {WifiSsid} ({IPv4Address})";
            }
            return HasIPv4 ? $"{Name} ({IPv4Address})" : $"{Name} (No IPv4)";
        }
    }

    /// <summary>
    /// Label cepat untuk dropdown pemilihan jaringan pada kartu rule.
    /// </summary>
    public string QuickLabel
    {
        get
        {
            string baseName = HasWifiSsid ? $"{Name} ({WifiSsid})" : Name;
            return IsDefault ? $"{baseName} (Default)" : baseName;
        }
    }

    /// <summary>
    /// Label jenis adapter dalam bahasa Inggris untuk UI.
    /// </summary>
    public string KindLabel => Kind switch
    {
        AdapterKind.WiFi => "Wi-Fi",
        AdapterKind.Ethernet => "Ethernet",
        AdapterKind.UsbTethering => "USB / Tethering",
        AdapterKind.Vpn => "VPN / Tunnel",
        _ => "Network"
    };
}
