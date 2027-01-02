using System.Net;
using System.Net.Sockets;
using System.Text;
using SplitConnect.Core.Models;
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
    [InlineData("[::1]:443", 80, "::1", 443)]
    [InlineData("[2001:db8::1]", 443, "2001:db8::1", 443)]
    public void TryParseHostPort_ParsesExpectedHostAndPort(
        string input, int defaultPort, string expectedHost, int expectedPort)
    {
        bool ok = LocalProxyServer.TryParseHostPort(input, defaultPort, out string host, out int port);
        Assert.True(ok);
        Assert.Equal(expectedHost, host);
        Assert.Equal(expectedPort, port);
    }

    [Theory]
    [InlineData("example.com:notaport")]
    [InlineData("example.com:99999")]
    [InlineData("example.com:")]
    [InlineData("[::1]:bad")]
    public void TryParseHostPort_RejectsMalformedPorts(string input)
    {
        bool ok = LocalProxyServer.TryParseHostPort(input, 443, out _, out _);
        Assert.False(ok);
    }

    [Fact]
    public async Task HttpGet_SplitConnectPac_ReturnsPacScriptWithoutCallingConnector()
    {
        var connector = new LoopbackMockConnector(echoPort: 1);

        await using var proxy = new LocalProxyServer(new LocalProxyOptions
        {
            RuleId = "r-pac",
            RuleName = "Firefox Main",
            AdapterName = "Wi-Fi 2",
            LocalBindIp = IPAddress.Loopback,
            LocalPort = 0
        }, connector);

        proxy.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.ActualPort);
        using NetworkStream stream = client.GetStream();

        byte[] req = Encoding.ASCII.GetBytes(
            $"GET /splitconnect.pac HTTP/1.1\r\nHost: 127.0.0.1:{proxy.ActualPort}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(req);

        using var reader = new StreamReader(stream, Encoding.ASCII);
        string response = await reader.ReadToEndAsync();

        Assert.StartsWith("HTTP/1.1 200 OK", response);
        Assert.Contains("Content-Type: application/x-ns-proxy-autoconfig", response);
        Assert.Contains($"SOCKS5 127.0.0.1:{proxy.ActualPort}", response);
        Assert.Null(connector.LastTargetHost);
    }

    [Fact]
    public async Task Socks5_HalfClose_CompletesResponseAfterClientShutsDownSend()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int echoPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var serverCts = new CancellationTokenSource();

        Task serverTask = Task.Run(async () =>
        {
            using TcpClient serverClient = await listener.AcceptTcpClientAsync(serverCts.Token);
            using NetworkStream ns = serverClient.GetStream();
            using var ms = new MemoryStream();
            byte[] buf = new byte[1024];
            int n;
            while ((n = await ns.ReadAsync(buf, serverCts.Token)) > 0)
            {
                ms.Write(buf, 0, n);
            }
            // Simulasi delay sebelum mengirim balasan penuh setelah client FIN (half-close)
            await Task.Delay(80, serverCts.Token);
            byte[] reply = Encoding.UTF8.GetBytes("FULL-REPLY:" + Encoding.UTF8.GetString(ms.ToArray()));
            await ns.WriteAsync(reply, serverCts.Token);
        });

        var connector = new LoopbackMockConnector(echoPort);
        await using var proxy = new LocalProxyServer(new LocalProxyOptions
        {
            RuleId = "r-halfclose",
            RuleName = "HalfClose",
            AdapterName = "Wi-Fi 2",
            LocalBindIp = IPAddress.Loopback,
            LocalPort = 0
        }, connector);

        try
        {
            proxy.Start();

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, proxy.ActualPort);
            using NetworkStream stream = client.GetStream();

            await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 });
            byte[] authReply = new byte[2];
            await stream.ReadExactlyAsync(authReply);

            byte[] domain = Encoding.ASCII.GetBytes("example.org");
            var req = new List<byte> { 0x05, 0x01, 0x00, 0x03, (byte)domain.Length };
            req.AddRange(domain);
            req.Add(0x00);
            req.Add(0x50);
            await stream.WriteAsync(req.ToArray());

            byte[] connectReply = new byte[10];
            await stream.ReadExactlyAsync(connectReply);
            Assert.Equal(0x00, connectReply[1]);

            byte[] payload = Encoding.UTF8.GetBytes("PING");
            await stream.WriteAsync(payload);
            client.Client.Shutdown(SocketShutdown.Send);

            using var reader = new StreamReader(stream, Encoding.UTF8);
            string fullReply = await reader.ReadToEndAsync();
            Assert.Equal("FULL-REPLY:PING", fullReply);
            await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally
        {
            serverCts.Cancel();
            listener.Stop();
        }
    }

    private sealed class StubAdapterService : INetworkAdapterService
    {
        private readonly NetworkAdapterInfo _adapter = new()
        {
            Id = "stub-loopback",
            Name = "Stub Loopback",
            Description = "Stub Loopback Adapter",
            Kind = AdapterKind.Ethernet,
            IsUp = true,
            IPv4Address = "127.0.0.1",
            InterfaceIndex = 1
        };

        public IReadOnlyList<NetworkAdapterInfo> GetAdapters(bool includeInactive = false) => [_adapter];

        public NetworkAdapterInfo? ResolveAdapter(string adapterId, string adapterName, IReadOnlyList<NetworkAdapterInfo>? cached = null) => _adapter;

        public Task<(bool Success, string Message)> SetDefaultAdapterAsync(
            NetworkAdapterInfo targetAdapter,
            IReadOnlyList<NetworkAdapterInfo> allAdapters,
            CancellationToken ct = default) => Task.FromResult((false, "Not supported in stub"));

        public Task<(bool Success, string Message)> ResetAutomaticMetricsAsync(
            IReadOnlyList<NetworkAdapterInfo> allAdapters,
            CancellationToken ct = default) => Task.FromResult((false, "Not supported in stub"));
    }

    private static int GetFreeLoopbackPort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    [Fact]
    public async Task Start_SecondListenerOnSamePort_ThrowsAddressAlreadyInUse()
    {
        var connector = new LoopbackMockConnector(echoPort: 1);

        await using var proxy1 = new LocalProxyServer(new LocalProxyOptions
        {
            RuleId = "r-port-1",
            RuleName = "Proxy 1",
            AdapterName = "Wi-Fi",
            LocalBindIp = IPAddress.Loopback,
            LocalPort = 0
        }, connector);

        proxy1.Start();

        await using var proxy2 = new LocalProxyServer(new LocalProxyOptions
        {
            RuleId = "r-port-2",
            RuleName = "Proxy 2",
            AdapterName = "Wi-Fi 2",
            LocalBindIp = IPAddress.Loopback,
            LocalPort = proxy1.ActualPort
        }, connector);

        SocketException ex = Assert.Throws<SocketException>(() => proxy2.Start());
        Assert.Equal(SocketError.AddressAlreadyInUse, ex.SocketErrorCode);
        Assert.False(proxy2.IsRunning);
    }

    [Fact]
    public async Task ProxyManagerService_StartRuleAsync_RejectsPortAlreadyBoundByExternalListener()
    {
        using var external = new TcpListener(IPAddress.Loopback, 0);
        external.Start();
        int occupiedPort = ((IPEndPoint)external.LocalEndpoint).Port;

        await using var manager = new ProxyManagerService(
            new StubAdapterService(),
            connector: new LoopbackMockConnector(echoPort: 1));

        var rule = new AppRouteRule
        {
            Id = "ext-conflict",
            Name = "ExternalConflict",
            AdapterId = "stub-loopback",
            AdapterName = "Stub Loopback",
            LocalPort = occupiedPort
        };

        var result = await manager.StartRuleAsync(rule, new AppSettings());

        Assert.False(result.Success);
        Assert.Contains("already in use", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, manager.RunningCount);
    }

    [Fact]
    public async Task ProxyManagerService_ConcurrentStartRulesOnSamePort_AllowsOnlyOneWinner()
    {
        int sharedPort = GetFreeLoopbackPort();

        await using var manager = new ProxyManagerService(
            new StubAdapterService(),
            connector: new LoopbackMockConnector(echoPort: 1));

        var rule1 = new AppRouteRule
        {
            Id = "race-1",
            Name = "Rule A",
            AdapterId = "stub-loopback",
            AdapterName = "Stub Loopback",
            LocalPort = sharedPort
        };
        var rule2 = new AppRouteRule
        {
            Id = "race-2",
            Name = "Rule B",
            AdapterId = "stub-loopback",
            AdapterName = "Stub Loopback",
            LocalPort = sharedPort
        };

        var settings = new AppSettings();
        var results = await Task.WhenAll(
            Task.Run(() => manager.StartRuleAsync(rule1, settings)),
            Task.Run(() => manager.StartRuleAsync(rule2, settings)));

        Assert.Equal(1, results.Count(r => r.Success));
        Assert.Equal(1, results.Count(r => !r.Success));
        Assert.Equal(1, manager.RunningCount);
    }

    [Fact]
    public async Task ProxyManagerService_RestartSameRuleOnSamePort_Succeeds()
    {
        int port = GetFreeLoopbackPort();

        await using var manager = new ProxyManagerService(
            new StubAdapterService(),
            connector: new LoopbackMockConnector(echoPort: 1));

        var rule = new AppRouteRule
        {
            Id = "restart-same",
            Name = "RestartRule",
            AdapterId = "stub-loopback",
            AdapterName = "Stub Loopback",
            LocalPort = port
        };

        var settings = new AppSettings();
        var first = await manager.StartRuleAsync(rule, settings);
        var second = await manager.StartRuleAsync(rule, settings);

        Assert.True(first.Success, first.Message);
        Assert.True(second.Success, second.Message);
        Assert.Equal(1, manager.RunningCount);
    }

    [Fact]
    public void ProxyManagerService_FindDuplicatePortRule_DetectsConflictAndExcludesSelf()
    {
        var rules = new List<AppRouteRule>
        {
            new() { Id = "r1", Name = "Edge Wi-Fi", LocalPort = 10801 },
            new() { Id = "r2", Name = "Firefox USB", LocalPort = 10802 }
        };

        // Rule baru tidak boleh memakai port rule yang sudah ada
        AppRouteRule? newConflict = ProxyManagerService.FindDuplicatePortRule(rules, 10801);
        Assert.NotNull(newConflict);
        Assert.Equal("r1", newConflict!.Id);

        // Edit rule sendiri pada port yang sama diperbolehkan
        Assert.Null(ProxyManagerService.FindDuplicatePortRule(rules, 10801, excludeRuleId: "r1"));

        // Edit rule r2 pindah ke port milik r1 ditolak
        AppRouteRule? editConflict = ProxyManagerService.FindDuplicatePortRule(rules, 10801, excludeRuleId: "r2");
        Assert.NotNull(editConflict);
        Assert.Equal("r1", editConflict!.Id);

        // Port kosong tidak konflik
        Assert.Null(ProxyManagerService.FindDuplicatePortRule(rules, 10803));
    }
}
