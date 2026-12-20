using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using SplitConnect.Core.Models;

namespace SplitConnect.Core.Networking;

/// <summary>
/// Kontrak layanan deteksi dan pencocokan antarmuka jaringan Windows.
/// </summary>
public interface INetworkAdapterService
{
    IReadOnlyList<NetworkAdapterInfo> GetAdapters(bool includeInactive = false);
    NetworkAdapterInfo? ResolveAdapter(string adapterId, string adapterName, IReadOnlyList<NetworkAdapterInfo>? cached = null);
    Task<(bool Success, string Message)> SetDefaultAdapterAsync(
        NetworkAdapterInfo targetAdapter,
        IReadOnlyList<NetworkAdapterInfo> allAdapters,
        CancellationToken ct = default);
    Task<(bool Success, string Message)> ResetAutomaticMetricsAsync(
        IReadOnlyList<NetworkAdapterInfo> allAdapters,
        CancellationToken ct = default);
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

        int defaultIfIndex = GetDefaultIPv4InterfaceIndex();
        IReadOnlyDictionary<Guid, (string Ssid, int SignalPercent)> wifiMap = GetConnectedWifiSsids();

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

            int interfaceIndex = 0;
            try
            {
                interfaceIndex = props?.GetIPv4Properties()?.Index ?? 0;
            }
            catch
            {
                // Abaikan jika adapter tidak memiliki indeks IPv4 aktif
            }

            bool isDefault = defaultIfIndex > 0 &&
                interfaceIndex == defaultIfIndex &&
                isUp &&
                !string.IsNullOrEmpty(ipv4) &&
                !isApipa;

            string wifiSsid = string.Empty;
            int wifiSignal = -1;
            if (Guid.TryParse(nic.Id, out Guid nicGuid) && wifiMap.TryGetValue(nicGuid, out var wifiInfo))
            {
                wifiSsid = wifiInfo.Ssid;
                wifiSignal = wifiInfo.SignalPercent;
            }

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
                MacAddress = mac,
                InterfaceIndex = interfaceIndex,
                IsDefault = isDefault,
                WifiSsid = wifiSsid,
                WifiSignalPercent = wifiSignal
            });
        }

        // Fallback bila GetBestInterface tidak mengembalikan adapter yang cocok (mis. non-Windows atau offline)
        if (!results.Any(a => a.IsDefault))
        {
            int fallbackIdx = results.FindIndex(a => a.IsUp && a.HasGateway && a.HasIPv4);
            if (fallbackIdx >= 0)
            {
                results[fallbackIdx] = results[fallbackIdx] with { IsDefault = true };
            }
        }

        // Urutkan: adapter default Windows paling atas, lalu aktif + punya gateway, lalu nama
        return results
            .OrderByDescending(a => a.IsDefault)
            .ThenByDescending(a => a.IsUp)
            .ThenByDescending(a => a.HasGateway)
            .ThenByDescending(a => a.HasIPv4)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Membaca InterfaceIndex antarmuka IPv4 default Windows dari tabel routing OS (0.0.0.0/0 metric terendah).
    /// </summary>
    public static int GetDefaultIPv4InterfaceIndex()
    {
        if (!OperatingSystem.IsWindows())
        {
            return 0;
        }

        try
        {
            // 1.1.1.1 dalam network byte order -> memicu lookup rute default internet Windows
            const uint probeDestIp = 0x01010101u;
            if (GetBestInterface(probeDestIp, out uint bestIndex) == 0 && bestIndex > 0)
            {
                return unchecked((int)bestIndex);
            }

            // Fallback ke 8.8.8.8
            const uint fallbackDestIp = 0x08080808u;
            if (GetBestInterface(fallbackDestIp, out uint fallbackIndex) == 0 && fallbackIndex > 0)
            {
                return unchecked((int)fallbackIndex);
            }
        }
        catch
        {
            // Abaikan error P/Invoke jika sistem sedang tidak memiliki rute aktif
        }

        return 0;
    }

    /// <summary>
    /// Membaca daftar SSID & kekuatan sinyal Wi-Fi yang sedang terkoneksi per GUID adapter lewat Native Wi-Fi API (wlanapi.dll).
    /// </summary>
    public static IReadOnlyDictionary<Guid, (string Ssid, int SignalPercent)> GetConnectedWifiSsids()
    {
        var result = new Dictionary<Guid, (string Ssid, int SignalPercent)>();
        if (!OperatingSystem.IsWindows())
        {
            return result;
        }

        IntPtr clientHandle = IntPtr.Zero;
        IntPtr interfaceListPtr = IntPtr.Zero;
        try
        {
            const uint wlanClientVersion = 2;
            uint openRc = WlanOpenHandle(wlanClientVersion, IntPtr.Zero, out _, out clientHandle);
            if (openRc != 0 || clientHandle == IntPtr.Zero)
            {
                return result;
            }

            uint enumRc = WlanEnumInterfaces(clientHandle, IntPtr.Zero, out interfaceListPtr);
            if (enumRc != 0 || interfaceListPtr == IntPtr.Zero)
            {
                return result;
            }

            int itemCount = Marshal.ReadInt32(interfaceListPtr, 0);
            if (itemCount is <= 0 or > 128)
            {
                return result;
            }

            for (int i = 0; i < itemCount; i++)
            {
                int itemOffset = 8 + (i * 532);
                byte[] guidBytes = new byte[16];
                Marshal.Copy(IntPtr.Add(interfaceListPtr, itemOffset), guidBytes, 0, 16);
                var ifaceGuid = new Guid(guidBytes);

                // wlan_interface_state_connected == 1
                int state = Marshal.ReadInt32(interfaceListPtr, itemOffset + 528);
                if (state != 1)
                {
                    continue;
                }

                IntPtr dataPtr = IntPtr.Zero;
                try
                {
                    // wlan_intf_opcode_current_connection == 7
                    uint queryRc = WlanQueryInterface(
                        clientHandle,
                        ref ifaceGuid,
                        7,
                        IntPtr.Zero,
                        out uint dataSize,
                        out dataPtr,
                        IntPtr.Zero);

                    if (queryRc != 0 || dataPtr == IntPtr.Zero || dataSize < 580)
                    {
                        continue;
                    }

                    int ssidLen = Marshal.ReadInt32(dataPtr, 520);
                    if (ssidLen is > 0 and <= 32)
                    {
                        byte[] ssidBytes = new byte[ssidLen];
                        Marshal.Copy(IntPtr.Add(dataPtr, 524), ssidBytes, 0, ssidLen);
                        string ssid = Encoding.UTF8.GetString(ssidBytes).Trim('\0').Trim();
                        if (!string.IsNullOrEmpty(ssid))
                        {
                            int signal = Math.Clamp(Marshal.ReadInt32(dataPtr, 576), 0, 100);
                            result[ifaceGuid] = (ssid, signal);
                        }
                    }
                }
                catch
                {
                    // Abaikan kegagalan per adapter (mis. izin lokasi Windows 11 membatasi akses SSID)
                }
                finally
                {
                    if (dataPtr != IntPtr.Zero)
                    {
                        WlanFreeMemory(dataPtr);
                    }
                }
            }
        }
        catch
        {
            // Abaikan jika layanan WLAN AutoConfig tidak tersedia atau API tidak didukung
        }
        finally
        {
            if (interfaceListPtr != IntPtr.Zero)
            {
                WlanFreeMemory(interfaceListPtr);
            }
            if (clientHandle != IntPtr.Zero)
            {
                WlanCloseHandle(clientHandle, IntPtr.Zero);
            }
        }

        return result;
    }

    /// <summary>
    /// Menyusun perintah netsh untuk memprioritaskan adapter target (metric=5) dan menaikkan metric adapter lain (metric=50).
    /// </summary>
    public static string BuildSetDefaultMetricCommand(int targetInterfaceIndex, IEnumerable<int> otherInterfaceIndices)
    {
        if (targetInterfaceIndex <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetInterfaceIndex), "Target interface index must be greater than zero.");
        }

        var parts = new List<string>
        {
            $"netsh interface ipv4 set interface {targetInterfaceIndex} metric=5"
        };

        var seen = new HashSet<int> { targetInterfaceIndex };
        foreach (int idx in otherInterfaceIndices)
        {
            if (idx > 0 && seen.Add(idx))
            {
                parts.Add($"netsh interface ipv4 set interface {idx} metric=50");
            }
        }

        return string.Join(" && ", parts);
    }

    /// <summary>
    /// Menyusun perintah netsh untuk mengembalikan metric IPv4 seluruh adapter aktif ke automatic.
    /// </summary>
    public static string BuildResetAutoMetricCommand(IEnumerable<int> interfaceIndices)
    {
        var parts = new List<string>();
        var seen = new HashSet<int>();
        foreach (int idx in interfaceIndices)
        {
            if (idx > 0 && seen.Add(idx))
            {
                parts.Add($"netsh interface ipv4 set interface {idx} metric=automatic");
            }
        }

        return string.Join(" && ", parts);
    }

    public async Task<(bool Success, string Message)> SetDefaultAdapterAsync(
        NetworkAdapterInfo targetAdapter,
        IReadOnlyList<NetworkAdapterInfo> allAdapters,
        CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return (false, "Changing the default network adapter is only supported on Windows.");
        }

        if (targetAdapter.InterfaceIndex <= 0 || !targetAdapter.IsUp || !targetAdapter.HasIPv4 || !targetAdapter.HasGateway)
        {
            return (false, $"Adapter '{targetAdapter.Name}' is offline or missing an IPv4 gateway/interface index.");
        }

        int[] otherIndices = allAdapters
            .Where(a => a.InterfaceIndex > 0 && a.InterfaceIndex != targetAdapter.InterfaceIndex && a.IsUp && a.HasGateway)
            .Select(a => a.InterfaceIndex)
            .ToArray();

        string batchCommand = BuildSetDefaultMetricCommand(targetAdapter.InterfaceIndex, otherIndices);
        var (ok, exitCode, errorMessage) = await RunElevatedCmdAsync(batchCommand, ct).ConfigureAwait(false);
        if (!ok)
        {
            return (false, errorMessage);
        }

        if (exitCode != 0)
        {
            return (false, $"Failed to switch default network to '{targetAdapter.Name}' (exit code {exitCode}).");
        }

        int newDefaultIndex = 0;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
            newDefaultIndex = GetDefaultIPv4InterfaceIndex();
            if (newDefaultIndex == targetAdapter.InterfaceIndex)
            {
                return (true, $"'{targetAdapter.Name}' is now the Windows Default network (metric=5).");
            }
        }

        return (false, $"Metric command succeeded, but Windows default route is still IF #{newDefaultIndex} instead of '{targetAdapter.Name}' (IF #{targetAdapter.InterfaceIndex}).");
    }

    public async Task<(bool Success, string Message)> ResetAutomaticMetricsAsync(
        IReadOnlyList<NetworkAdapterInfo> allAdapters,
        CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return (false, "Resetting IPv4 interface metrics is only supported on Windows.");
        }

        int[] activeIndices = allAdapters
            .Where(a => a.InterfaceIndex > 0 && a.IsUp && a.HasIPv4)
            .Select(a => a.InterfaceIndex)
            .ToArray();

        string batchCommand = BuildResetAutoMetricCommand(activeIndices);
        if (string.IsNullOrWhiteSpace(batchCommand))
        {
            return (false, "No active IPv4 adapters found to reset.");
        }

        var (ok, exitCode, errorMessage) = await RunElevatedCmdAsync(batchCommand, ct).ConfigureAwait(false);
        if (!ok)
        {
            return (false, errorMessage);
        }

        await Task.Delay(350, ct).ConfigureAwait(false);
        if (exitCode == 0)
        {
            return (true, "Restored Windows automatic IPv4 metrics on active adapters.");
        }

        return (false, $"Failed to reset automatic IPv4 metrics (exit code {exitCode}).");
    }

    private static async Task<(bool Started, int ExitCode, string ErrorMessage)> RunElevatedCmdAsync(
        string batchCommand,
        CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {batchCommand}",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return (false, -1, "Failed to start elevated command.");
            }

            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return (true, proc.ExitCode, string.Empty);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, 1223, "Administrator permission (UAC) was cancelled.");
        }
        catch (Exception ex)
        {
            return (false, -1, $"Elevation error: {ex.Message}");
        }
    }

    [DllImport("iphlpapi.dll", SetLastError = false)]
    private static extern uint GetBestInterface(uint dwDestAddr, out uint lpdwBestIfIndex);

    [DllImport("wlanapi.dll", SetLastError = false)]
    private static extern uint WlanOpenHandle(
        uint dwClientVersion,
        IntPtr pReserved,
        out uint pdwNegotiatedVersion,
        out IntPtr phClientHandle);

    [DllImport("wlanapi.dll", SetLastError = false)]
    private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

    [DllImport("wlanapi.dll", SetLastError = false)]
    private static extern void WlanFreeMemory(IntPtr pMemory);

    [DllImport("wlanapi.dll", SetLastError = false)]
    private static extern uint WlanEnumInterfaces(
        IntPtr hClientHandle,
        IntPtr pReserved,
        out IntPtr ppInterfaceList);

    [DllImport("wlanapi.dll", SetLastError = false)]
    private static extern uint WlanQueryInterface(
        IntPtr hClientHandle,
        ref Guid pInterfaceGuid,
        int opCode,
        IntPtr pReserved,
        out uint pdwDataSize,
        out IntPtr ppData,
        IntPtr pWlanOpcodeValueType);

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
