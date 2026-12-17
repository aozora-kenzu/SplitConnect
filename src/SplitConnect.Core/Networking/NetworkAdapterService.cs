using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using SplitConnect.Core.Models;

namespace SplitConnect.Core.Networking;

/// <summary>
/// Kontrak layanan deteksi dan pencocokan antarmuka jaringan Windows.
/// </summary>
public interface INetworkAdapterService
{
    IReadOnlyList<NetworkAdapterInfo> GetAdapters(bool includeInactive = false);
    NetworkAdapterInfo? ResolveAdapter(string adapterId, string adapterName, IReadOnlyList<NetworkAdapterInfo>? cached = null);
}

/// <summary>
/// Membaca daftar antarmuka jaringan (Wi-Fi, Ethernet, USB Tethering/RNDIS, VPN) dari OS.
/// </summary>
public sealed class NetworkAdapterService : INetworkAdapterService
{
    private static readonly string[] UsbTetheringKeywords =
    [
        "rndis",
        "remote ndis",
        "tethering",
        "android",
        "apple mobile device ethernet",
        "usb ethernet",
        "usb network",
        "cellular",
        "mobile broadband",
        "wwan"
    ];

    private static readonly string[] VpnKeywords =
    [
        "wintun",
        "wireguard",
        "openvpn",
        "tap-windows",
        "tailscale",
        "zerotier",
        "nordlynx",
        "warp",
        "cloudflare",
        "vpn",
        "hamachi",
        "radmin",
        "cisco anyconnect",
        "fortinet"
    ];

    private static readonly string[] IgnoredDescriptionKeywords =
    [
        "kernel debug",
        "teredo",
        "isatap",
        "6to4",
        "pseudo-interface",
        "wan miniport",
        "wi-fi direct virtual"
    ];

    public IReadOnlyList<NetworkAdapterInfo> GetAdapters(bool includeInactive = false)
    {
        var results = new List<NetworkAdapterInfo>();
        NetworkInterface[] interfaces;

        try
        {
            interfaces = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch
        {
            return results;
        }

        foreach (NetworkInterface nic in interfaces)
        {
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
            {
                // Izinkan tunnel jika memang adapter VPN yang dikenali
                if (!LooksLikeVpn(nic.Name, nic.Description))
                {
                    continue;
                }
            }

            if (ShouldIgnoreInterface(nic.Name, nic.Description))
            {
                continue;
            }

            bool isUp = nic.OperationalStatus == OperationalStatus.Up;
            IPInterfaceProperties? props = null;
            try
            {
                props = nic.GetIPProperties();
            }
            catch
            {
                // Abaikan adapter yang propertinya tidak dapat dibaca saat transisi state
            }

            UnicastIPAddressInformation? ipv4Info = props?.UnicastAddresses
                .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(u.Address));

            string ipv4 = ipv4Info?.Address.ToString() ?? string.Empty;
            string subnet = ipv4Info?.IPv4Mask?.ToString() ?? string.Empty;

            // Lewati alamat APIPA (169.254.x.x) jika hanya meminta adapter aktif siap pakai
            bool isApipa = ipv4.StartsWith("169.254.", StringComparison.Ordinal);
            if (!includeInactive && (!isUp || string.IsNullOrEmpty(ipv4) || isApipa))
            {
                continue;
            }

            string gateway = props?.GatewayAddresses
                .Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))
                ?.ToString() ?? string.Empty;

            var dnsServers = props?.DnsAddresses
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                .Select(a => a.ToString())
                .Distinct(StringComparer.Ordinal)
                .ToList() ?? [];

            string mac = FormatMac(nic.GetPhysicalAddress());
            long speedMbps = nic.Speed > 0 ? nic.Speed / 1_000_000 : 0;
            AdapterKind kind = ClassifyAdapter(nic.NetworkInterfaceType, nic.Name, nic.Description);

            results.Add(new NetworkAdapterInfo
            {
                Id = nic.Id,
                Name = nic.Name,
                Description = nic.Description,
                Kind = kind,
                IsUp = isUp,
                IPv4Address = ipv4,
                SubnetMask = subnet,
                GatewayAddress = gateway,
                DnsServers = dnsServers,
                SpeedMbps = speedMbps,
                MacAddress = mac
            });
        }

        // Urutkan: aktif + punya gateway di atas, lalu WiFi/Tethering/Ethernet, lalu nama
        return results
            .OrderByDescending(a => a.IsUp)
            .ThenByDescending(a => a.HasGateway)
            .ThenByDescending(a => a.HasIPv4)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public NetworkAdapterInfo? ResolveAdapter(
        string adapterId,
        string adapterName,
        IReadOnlyList<NetworkAdapterInfo>? cached = null)
    {
        IReadOnlyList<NetworkAdapterInfo> adapters = cached ?? GetAdapters(includeInactive: true);

        if (!string.IsNullOrWhiteSpace(adapterId))
        {
            NetworkAdapterInfo? byId = adapters.FirstOrDefault(
                a => string.Equals(a.Id, adapterId, StringComparison.OrdinalIgnoreCase));
            if (byId is not null)
            {
                return byId;
            }
        }

        if (!string.IsNullOrWhiteSpace(adapterName))
        {
            NetworkAdapterInfo? byName = adapters.FirstOrDefault(
                a => string.Equals(a.Name, adapterName, StringComparison.OrdinalIgnoreCase));
            if (byName is not null)
            {
                return byName;
            }
        }

        return null;
    }

    /// <summary>
    /// Mengklasifikasikan jenis adapter berdasarkan NetworkInterfaceType dan kata kunci nama/deskripsi.
    /// </summary>
    public static AdapterKind ClassifyAdapter(NetworkInterfaceType type, string name, string description)
    {
        if (LooksLikeVpn(name, description))
        {
            return AdapterKind.Vpn;
        }

        if (LooksLikeUsbTethering(name, description))
        {
            return AdapterKind.UsbTethering;
        }

        if (type == NetworkInterfaceType.Wireless80211 ||
            name.Contains("wi-fi", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("wifi", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("wireless", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("wi-fi", StringComparison.OrdinalIgnoreCase))
        {
            return AdapterKind.WiFi;
        }

        if (type is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT)
        {
            return AdapterKind.Ethernet;
        }

        return AdapterKind.Other;
    }

    private static bool LooksLikeUsbTethering(string name, string description)
    {
        foreach (string kw in UsbTetheringKeywords)
        {
            if (name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                description.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool LooksLikeVpn(string name, string description)
    {
        foreach (string kw in VpnKeywords)
        {
            if (name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                description.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ShouldIgnoreInterface(string name, string description)
    {
        foreach (string kw in IgnoredDescriptionKeywords)
        {
            if (name.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                description.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string FormatMac(PhysicalAddress address)
    {
        byte[] bytes = address.GetAddressBytes();
        if (bytes.Length == 0)
        {
            return string.Empty;
        }
        return string.Join(":", bytes.Select(b => b.ToString("X2")));
    }
}
