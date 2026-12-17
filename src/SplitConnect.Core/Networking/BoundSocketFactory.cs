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
        CancellationToken ct);
}

/// <summary>
/// Implementasi produksi yang membuat soket TCP terikat secara ketat (Socket.Bind) ke IPv4 adapter target.
/// </summary>
public sealed class BoundSocketConnector : IBoundConnector
{
    private readonly BoundDnsResolver _dnsResolver;

    public BoundSocketConnector(BoundDnsResolver dnsResolver)
    {
        _dnsResolver = dnsResolver;
    }

    public async Task<Socket> ConnectAsync(
        string targetHost,
        int targetPort,
        IPAddress localBindIp,
        IReadOnlyList<string> dnsServers,
        string fallbackDns,
        bool useBoundDns,
        int connectTimeoutMs,
        CancellationToken ct)
    {
        // Resolusi domain lewat DNS terikat jika bukan alamat IP literal
        DnsResolutionResult resolved = await _dnsResolver.ResolveIPv4Async(
            targetHost,
            localBindIp,
            dnsServers,
            fallbackDns,
            useBoundDns,
            timeoutMs: Math.Min(connectTimeoutMs, 5000),
            ct: ct).ConfigureAwait(false);

        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true
        };

        try
        {
            // Ikat soket keluar ke IP lokal adapter agar Windows memaksa trafik melewati interface tersebut
            socket.Bind(new IPEndPoint(localBindIp, 0));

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
