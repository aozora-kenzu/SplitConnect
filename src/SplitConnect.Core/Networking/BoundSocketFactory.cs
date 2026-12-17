using System.Net;
using System.Net.Sockets;

namespace SplitConnect.Core.Networking;

/// <summary>
/// Abstraksi konektor keluar terikat adapter agar LocalProxyServer mudah diuji secara unit test.
/// </summary>
public interface IBoundConnector
{
    Task<Socket> ConnectAsync(
        string targetHost,
        int targetPort,
        IPAddress localBindIp,
        IReadOnlyList<string> dnsServers,
        string fallbackDns,
        bool useBoundDns,
        int connectTimeoutMs,
        CancellationToken ct,
        int interfaceIndex = 0);
}

/// <summary>
/// Implementasi produksi yang membuat soket TCP terikat secara ketat (IP_UNICAST_IF + Socket.Bind)
/// ke antarmuka IPv4 adapter target.
/// </summary>
public sealed class BoundSocketConnector : IBoundConnector
{
    /// <summary>
    /// Konstanta Winsock IPPROTO_IP / IP_UNICAST_IF (ws2ipdef.h) untuk memaksa antarmuka keluar IPv4.
    /// </summary>
    public const int IpUnicastIfOption = 31;

    private readonly BoundDnsResolver _dnsResolver;

    public BoundSocketConnector(BoundDnsResolver dnsResolver)
    {
        _dnsResolver = dnsResolver;
    }

    /// <summary>
    /// Mengonversi interface index IPv4 ke network byte order (big-endian) sesuai spesifikasi Winsock IP_UNICAST_IF.
    /// </summary>
    public static int EncodeUnicastInterfaceIndex(int interfaceIndex) =>
        IPAddress.HostToNetworkOrder(interfaceIndex);

    /// <summary>
    /// Menerapkan IP_UNICAST_IF (pada Windows bila interfaceIndex valid) lalu mengikat soket ke IPv4 lokal adapter.
    /// </summary>
    public static bool TryBindToInterface(Socket socket, IPAddress localBindIp, int interfaceIndex)
    {
        bool appliedUnicastIf = false;
        if (OperatingSystem.IsWindows() &&
            interfaceIndex > 0 &&
            socket.AddressFamily == AddressFamily.InterNetwork &&
            !IPAddress.IsLoopback(localBindIp))
        {
            try
            {
                int netOrderIndex = EncodeUnicastInterfaceIndex(interfaceIndex);
                socket.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)IpUnicastIfOption, netOrderIndex);
                appliedUnicastIf = true;
            }
            catch (SocketException)
            {
                // Tetap lanjut dengan Socket.Bind apabila driver tidak mendukung IP_UNICAST_IF
            }
            catch (PlatformNotSupportedException)
            {
                // Abaikan pada platform non-Windows
            }
        }

        socket.Bind(new IPEndPoint(localBindIp, 0));
        return appliedUnicastIf;
    }

    public async Task<Socket> ConnectAsync(
        string targetHost,
        int targetPort,
        IPAddress localBindIp,
        IReadOnlyList<string> dnsServers,
        string fallbackDns,
        bool useBoundDns,
        int connectTimeoutMs,
        CancellationToken ct,
        int interfaceIndex = 0)
    {
        // Resolusi domain lewat DNS terikat jika bukan alamat IP literal
        DnsResolutionResult resolved = await _dnsResolver.ResolveIPv4Async(
            targetHost,
            localBindIp,
            dnsServers,
            fallbackDns,
            useBoundDns,
            timeoutMs: Math.Min(connectTimeoutMs, 5000),
            interfaceIndex: interfaceIndex,
            ct: ct).ConfigureAwait(false);

        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true
        };

        try
        {
            // Terapkan IP_UNICAST_IF + Socket.Bind agar Windows memaksa trafik melewati adapter target
            // termasuk ketika dua adapter memiliki gateway/subnet sama (mis. 192.168.1.1)
            TryBindToInterface(socket, localBindIp, interfaceIndex);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(Math.Clamp(connectTimeoutMs, 1500, 60000));

            await socket.ConnectAsync(new IPEndPoint(resolved.Address, targetPort), timeoutCts.Token)
                .ConfigureAwait(false);

            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
