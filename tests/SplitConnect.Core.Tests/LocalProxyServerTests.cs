using System.Net;
using System.Net.Sockets;
using System.Text;
using SplitConnect.Core.Networking;
using Xunit;

namespace SplitConnect.Core.Tests;

public sealed class LocalProxyServerTests
{
    private sealed class LoopbackMockConnector : IBoundConnector
    {
        private readonly int _echoPort;
        public string? LastTargetHost { get; private set; }
        public int LastTargetPort { get; private set; }
        public IPAddress? LastBindIp { get; private set; }
        public int LastInterfaceIndex { get; private set; }

        public LoopbackMockConnector(int echoPort)
        {
            _echoPort = echoPort;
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
            LastTargetHost = targetHost;
            LastTargetPort = targetPort;
            LastBindIp = localBindIp;
            LastInterfaceIndex = interfaceIndex;

            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, _echoPort), ct);
            return socket;
        }
    }

    private static (TcpListener Listener, int Port, CancellationTokenSource Cts, Task LoopTask) StartEchoServer()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var cts = new CancellationTokenSource();

        Task loopTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    TcpClient client = await listener.AcceptTcpClientAsync(cts.Token);
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        using (NetworkStream stream = client.GetStream())
                        {
                            byte[] buf = new byte[4096];
                            int read = await stream.ReadAsync(buf, cts.Token);
                            if (read > 0)
                            {
                                await stream.WriteAsync(buf.AsMemory(0, read), cts.Token);
                            }
                        }
                    }, cts.Token);
                }
                catch
                {
                    break;
                }
            }
        });

        return (listener, port, cts, loopTask);
    }

    [Fact]
    public async Task Socks5_DomainConnect_RelaysPayloadAndUpdatesCounters()
    {
        var (echoListener, echoPort, echoCts, _) = StartEchoServer();
        var connector = new LoopbackMockConnector(echoPort);

        await using var proxy = new LocalProxyServer(new LocalProxyOptions
        {
            RuleId = "r1",
            RuleName = "Edge",
            AdapterName = "Wi-Fi",
            LocalBindIp = IPAddress.Loopback,
            InterfaceIndex = 18,
            LocalPort = 0
        }, connector);

        try
        {
            proxy.Start();
            Assert.True(proxy.IsRunning);
            Assert.True(proxy.ActualPort > 0);

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, proxy.ActualPort);
            using NetworkStream stream = client.GetStream();

            // 1. Handshake SOCKS5 NoAuth
            await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 });
            byte[] authReply = new byte[2];
            await stream.ReadExactlyAsync(authReply);
            Assert.Equal(new byte[] { 0x05, 0x00 }, authReply);

            // 2. CONNECT ke domain "example.org:443"
            byte[] domain = Encoding.ASCII.GetBytes("example.org");
            var req = new List<byte> { 0x05, 0x01, 0x00, 0x03, (byte)domain.Length };
            req.AddRange(domain);
            req.Add(0x01); // 443 high byte
            req.Add(0xBB); // 443 low byte
            await stream.WriteAsync(req.ToArray());

            byte[] connectReply = new byte[10];
            await stream.ReadExactlyAsync(connectReply);
            Assert.Equal(0x05, connectReply[0]);
            Assert.Equal(0x00, connectReply[1]); // Succeeded

            // 3. Uji relay dua arah
            byte[] payload = Encoding.UTF8.GetBytes("HELLO-SPLITCONNECT");
            await stream.WriteAsync(payload);

            byte[] echoed = new byte[payload.Length];
            await stream.ReadExactlyAsync(echoed);
            Assert.Equal("HELLO-SPLITCONNECT", Encoding.UTF8.GetString(echoed));

            Assert.Equal("example.org", connector.LastTargetHost);
            Assert.Equal(443, connector.LastTargetPort);
            Assert.Equal(18, connector.LastInterfaceIndex);
            Assert.True(proxy.Counters.TotalConnections >= 1);
            Assert.True(proxy.Counters.BytesSent >= payload.Length);
            Assert.True(proxy.Counters.BytesReceived >= payload.Length);
        }
        finally
        {
            echoCts.Cancel();
            echoListener.Stop();
        }
    }

    [Fact]
    public async Task HttpConnect_EstablishesTunnelAndRelaysPayload()
    {
        var (echoListener, echoPort, echoCts, _) = StartEchoServer();
        var connector = new LoopbackMockConnector(echoPort);

        await using var proxy = new LocalProxyServer(new LocalProxyOptions
        {
            RuleId = "r2",
            RuleName = "Firefox",
            AdapterName = "USB Tethering",
            LocalBindIp = IPAddress.Loopback,
            LocalPort = 0
        }, connector);

        try
        {
            proxy.Start();

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, proxy.ActualPort);
            using NetworkStream stream = client.GetStream();

            byte[] connectReq = Encoding.ASCII.GetBytes(
                "CONNECT api.github.com:443 HTTP/1.1\r\nHost: api.github.com:443\r\n\r\n");
            await stream.WriteAsync(connectReq);

            byte[] headerBuf = new byte[256];
            int read = await stream.ReadAsync(headerBuf);
            string responseText = Encoding.ASCII.GetString(headerBuf, 0, read);
            Assert.StartsWith("HTTP/1.1 200 Connection Established", responseText);

            byte[] payload = Encoding.UTF8.GetBytes("TUNNEL-OK");
            await stream.WriteAsync(payload);

            byte[] echoed = new byte[payload.Length];
            await stream.ReadExactlyAsync(echoed);
            Assert.Equal("TUNNEL-OK", Encoding.UTF8.GetString(echoed));

            Assert.Equal("api.github.com", connector.LastTargetHost);
            Assert.Equal(443, connector.LastTargetPort);
        }
        finally
        {
            echoCts.Cancel();
            echoListener.Stop();
        }
    }

    [Theory]
    [InlineData("example.com:8443", 443, "example.com", 8443)]
    [InlineData("example.com", 443, "example.com", 443)]
    [InlineData("192.168.1.1:8080", 80, "192.168.1.1", 8080)]
    public void TryParseHostPort_ParsesExpectedHostAndPort(
        string input, int defaultPort, string expectedHost, int expectedPort)
    {
        bool ok = LocalProxyServer.TryParseHostPort(input, defaultPort, out string host, out int port);
        Assert.True(ok);
        Assert.Equal(expectedHost, host);
        Assert.Equal(expectedPort, port);
    }
}
