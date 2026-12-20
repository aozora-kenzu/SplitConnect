using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SplitConnect.Core.Models;

namespace SplitConnect.Core.Networking;

/// <summary>
/// Konfigurasi runtime untuk satu instance LocalProxyServer.
/// </summary>
public sealed record LocalProxyOptions
{
    public required string RuleId { get; init; }
    public required string RuleName { get; init; }
    public required string AdapterName { get; init; }
    public required IPAddress LocalBindIp { get; init; }
    public int InterfaceIndex { get; init; }
    public required int LocalPort { get; init; }
    public IReadOnlyList<string> DnsServers { get; init; } = Array.Empty<string>();
    public string FallbackDns { get; init; } = "1.1.1.1";
    public bool UseBoundDns { get; init; } = true;
    public int ConnectTimeoutMs { get; init; } = 10000;
    public bool LogIndividualConnections { get; init; } = true;
}

/// <summary>
/// Server proxy lokal dual-protocol (SOCKS5 RFC 1928 + HTTP/HTTPS CONNECT) pada satu port loopback.
/// Mendeteksi protokol otomatis dari byte pertama setiap koneksi masuk.
/// </summary>
public sealed class LocalProxyServer : IAsyncDisposable
{
    public const string PacPath = "/splitconnect.pac";
    private const int RelayBufferSize = 32 * 1024;
    private const int MaxHttpHeaderBytes = 64 * 1024;

    private readonly LocalProxyOptions _options;
    private readonly IBoundConnector _connector;
    private readonly Action<TrafficLogEntry>? _logCallback;
    private readonly ProxyRouteCounters _counters = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;
    private string _lastError = string.Empty;
    private DateTimeOffset? _startedAtUtc;

    public LocalProxyServer(
        LocalProxyOptions options,
        IBoundConnector connector,
        Action<TrafficLogEntry>? logCallback = null)
    {
        _options = options;
        _connector = connector;
        _logCallback = logCallback;
    }

    public bool IsRunning => _listener is not null && _cts is not null && !_cts.IsCancellationRequested;
    public int ActualPort { get; private set; }
    public LocalProxyOptions Options => _options;
    public ProxyRouteCounters Counters => _counters;

    public RouteRuntimeSnapshot GetSnapshot() => new()
    {
        RuleId = _options.RuleId,
        IsRunning = IsRunning,
        LocalPort = ActualPort > 0 ? ActualPort : _options.LocalPort,
        BoundAdapterName = _options.AdapterName,
        BoundIPv4 = _options.LocalBindIp.ToString(),
        ActiveConnections = _counters.ActiveConnections,
        TotalConnections = _counters.TotalConnections,
        BytesSent = _counters.BytesSent,
        BytesReceived = _counters.BytesReceived,
        LastTargetHost = _counters.LastTargetHost,
        LastError = _lastError,
        StartedAtUtc = _startedAtUtc
    };

    public void Start()
    {
        if (IsRunning)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        var listener = new TcpListener(IPAddress.Loopback, _options.LocalPort);
        if (OperatingSystem.IsWindows())
        {
            listener.ExclusiveAddressUse = true;
        }

        try
        {
            listener.Start(backlog: 128);
        }
        catch
        {
            try
            {
                listener.Stop();
            }
            catch
            {
                // Abaikan error saat cleanup listener yang gagal bind
            }

            cts.Dispose();
            throw;
        }

        _cts = cts;
        _listener = listener;

        ActualPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _startedAtUtc = DateTimeOffset.UtcNow;
        _lastError = string.Empty;

        string ifSuffix = _options.InterfaceIndex > 0 ? $", ifIndex={_options.InterfaceIndex}" : string.Empty;
        EmitLog(
            LogLevelKind.Success,
            "PROXY",
            $"Listening on 127.0.0.1:{ActualPort} -> bound to {_options.AdapterName} ({_options.LocalBindIp}{ifSuffix})");

        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        if (_cts is null)
        {
            return;
        }

        try
        {
            _cts.Cancel();
        }
        catch
        {
            // Abaikan jika sudah dibatalkan
        }

        try
        {
            _listener?.Stop();
        }
        catch
        {
            // Abaikan error saat menutup listener
        }

        if (_acceptLoopTask is not null)
        {
            try
            {
                await _acceptLoopTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Abaikan timeout shutdown
            }
        }

        _listener = null;
        _cts.Dispose();
        _cts = null;
        _acceptLoopTask = null;

        EmitLog(LogLevelKind.Info, "PROXY", $"Stopped proxy on 127.0.0.1:{ActualPort}");
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        TcpListener? listener = _listener;
        if (listener is null)
        {
            return;
        }

        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                EmitLog(LogLevelKind.Error, "PROXY", $"Accept error: {ex.Message}");
                await Task.Delay(100, ct).ConfigureAwait(false);
                continue;
            }

            client.NoDelay = true;
            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                using NetworkStream clientStream = client.GetStream();
                byte[] peek = new byte[1];
                int read = await clientStream.ReadAsync(peek, ct).ConfigureAwait(false);
                if (read == 0)
                {
                    return;
                }

                // Byte 0x05 menandakan SOCKS5 (RFC 1928); karakter ASCII menandakan HTTP/HTTPS proxy
                if (peek[0] == 0x05)
                {
                    await HandleSocks5Async(clientStream, ct).ConfigureAwait(false);
                }
                else
                {
                    await HandleHttpProxyAsync(clientStream, peek[0], ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Shutdown normal
            }
            catch (IOException)
            {
                // Klien memutus koneksi lebih awal
            }
            catch (SocketException)
            {
                // Koneksi soket ditutup oleh peer
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                EmitLog(LogLevelKind.Warning, "PROXY", $"Connection error: {ex.Message}");
            }
        }
    }

    private async Task HandleSocks5Async(NetworkStream clientStream, CancellationToken ct)
    {
        // 1. Handshake metode autentikasi
        byte[] nMethodsBuf = new byte[1];
        if (!await ReadExactAsync(clientStream, nMethodsBuf, ct).ConfigureAwait(false))
        {
            return;
        }

        int nMethods = nMethodsBuf[0];
        if (nMethods == 0)
        {
            return;
        }

        byte[] methods = new byte[nMethods];
        if (!await ReadExactAsync(clientStream, methods, ct).ConfigureAwait(false))
        {
            return;
        }

        bool supportsNoAuth = Array.IndexOf(methods, (byte)0x00) >= 0;
        if (!supportsNoAuth)
        {
            await clientStream.WriteAsync(new byte[] { 0x05, 0xFF }, ct).ConfigureAwait(false);
            return;
        }

        await clientStream.WriteAsync(new byte[] { 0x05, 0x00 }, ct).ConfigureAwait(false);

        // 2. Permintaan CONNECT
        byte[] header = new byte[4];
        if (!await ReadExactAsync(clientStream, header, ct).ConfigureAwait(false))
        {
            return;
        }

        if (header[0] != 0x05)
        {
            return;
        }

        byte cmd = header[1];
        byte atyp = header[3];

        if (cmd != 0x01)
        {
            await SendSocks5ReplyAsync(clientStream, 0x07, ct).ConfigureAwait(false); // Command not supported
            return;
        }

        string targetHost;
        if (atyp == 0x01)
        {
            byte[] ipBytes = new byte[4];
            if (!await ReadExactAsync(clientStream, ipBytes, ct).ConfigureAwait(false))
            {
                return;
            }
            targetHost = new IPAddress(ipBytes).ToString();
        }
        else if (atyp == 0x03)
        {
            byte[] lenBuf = new byte[1];
            if (!await ReadExactAsync(clientStream, lenBuf, ct).ConfigureAwait(false))
            {
                return;
            }
            byte[] domainBytes = new byte[lenBuf[0]];
            if (!await ReadExactAsync(clientStream, domainBytes, ct).ConfigureAwait(false))
            {
                return;
            }
            targetHost = Encoding.ASCII.GetString(domainBytes);
        }
        else if (atyp == 0x04)
        {
            // Baca sisa 16 byte alamat IPv6 + 2 byte port lalu tolak bersih agar klien fallback ke IPv4
            byte[] skip = new byte[18];
            await ReadExactAsync(clientStream, skip, ct).ConfigureAwait(false);
            await SendSocks5ReplyAsync(clientStream, 0x08, ct).ConfigureAwait(false); // Address type not supported
            return;
        }
        else
        {
            await SendSocks5ReplyAsync(clientStream, 0x08, ct).ConfigureAwait(false);
            return;
        }

        byte[] portBytes = new byte[2];
        if (!await ReadExactAsync(clientStream, portBytes, ct).ConfigureAwait(false))
        {
            return;
        }
        int targetPort = (portBytes[0] << 8) | portBytes[1];

        Socket? remoteSocket = null;
        try
        {
            remoteSocket = await _connector.ConnectAsync(
                targetHost,
                targetPort,
                _options.LocalBindIp,
                _options.DnsServers,
                _options.FallbackDns,
                _options.UseBoundDns,
                _options.ConnectTimeoutMs,
                ct,
                _options.InterfaceIndex).ConfigureAwait(false);
        }
        catch (SocketException sex)
        {
            byte replyCode = sex.SocketErrorCode == SocketError.ConnectionRefused ? (byte)0x05 : (byte)0x04;
            await SendSocks5ReplyAsync(clientStream, replyCode, ct).ConfigureAwait(false);
            EmitLog(LogLevelKind.Warning, "SOCKS5", $"Failed {targetHost}:{targetPort} -> {sex.SocketErrorCode}", targetHost);
            return;
        }
        catch (Exception ex)
        {
            await SendSocks5ReplyAsync(clientStream, 0x04, ct).ConfigureAwait(false);
            EmitLog(LogLevelKind.Warning, "SOCKS5", $"Failed {targetHost}:{targetPort} -> {ex.Message}", targetHost);
            return;
        }

        using (remoteSocket)
        using (var remoteStream = new NetworkStream(remoteSocket, ownsSocket: false))
        {
            await SendSocks5ReplyAsync(clientStream, 0x00, ct).ConfigureAwait(false);

            _counters.OnConnectionOpened(targetHost);
            if (_options.LogIndividualConnections)
            {
                EmitLog(LogLevelKind.Traffic, "SOCKS5", $"{targetHost}:{targetPort} via {_options.LocalBindIp}", targetHost);
            }

            try
            {
                await RelayBidirectionalAsync(clientStream, remoteStream, ct).ConfigureAwait(false);
            }
            finally
            {
                _counters.OnConnectionClosed();
            }
        }
    }

    private async Task HandleHttpProxyAsync(NetworkStream clientStream, byte firstByte, CancellationToken ct)
    {
        (byte[] rawBlock, int headerEndIndex) = await ReadHttpHeaderBlockAsync(clientStream, firstByte, ct)
            .ConfigureAwait(false);
        if (headerEndIndex < 0)
        {
            return;
        }

        string headerText = Encoding.ASCII.GetString(rawBlock, 0, headerEndIndex);
        int extraBodyLength = rawBlock.Length - (headerEndIndex + 4);

        string[] lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0)
        {
            return;
        }

        string[] requestParts = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (requestParts.Length < 3)
        {
            await WriteHttpStatusAsync(clientStream, "400 Bad Request", ct).ConfigureAwait(false);
            return;
        }

        string method = requestParts[0];
        string target = requestParts[1];
        string version = requestParts[2];

        if (IsPacRequest(method, target))
        {
            await ServePacFileAsync(clientStream, method, ct).ConfigureAwait(false);
            return;
        }

        if (string.Equals(method, "CONNECT", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryParseHostPort(target, 443, out string host, out int port))
            {
                await WriteHttpStatusAsync(clientStream, "400 Bad Request", ct).ConfigureAwait(false);
                return;
            }

            Socket? remoteSocket;
            try
            {
                remoteSocket = await _connector.ConnectAsync(
                    host,
                    port,
                    _options.LocalBindIp,
                    _options.DnsServers,
                    _options.FallbackDns,
                    _options.UseBoundDns,
                    _options.ConnectTimeoutMs,
                    ct,
                    _options.InterfaceIndex).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await WriteHttpStatusAsync(clientStream, "502 Bad Gateway", ct).ConfigureAwait(false);
                EmitLog(LogLevelKind.Warning, "HTTP", $"CONNECT failed {host}:{port} -> {ex.Message}", host);
                return;
            }

            using (remoteSocket)
            using (var remoteStream = new NetworkStream(remoteSocket, ownsSocket: false))
            {
                byte[] okResp = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 Connection Established\r\nProxy-Agent: SplitConnect/1.0\r\n\r\n");
                await clientStream.WriteAsync(okResp, ct).ConfigureAwait(false);

                _counters.OnConnectionOpened(host);
                if (_options.LogIndividualConnections)
                {
                    EmitLog(LogLevelKind.Traffic, "HTTP", $"CONNECT {host}:{port} via {_options.LocalBindIp}", host);
                }

                try
                {
                    await RelayBidirectionalAsync(clientStream, remoteStream, ct).ConfigureAwait(false);
                }
                finally
                {
                    _counters.OnConnectionClosed();
                }
            }
        }
        else
        {
            // Permintaan HTTP biasa (non-CONNECT)
            string host;
            int port;
            string relativePath;

            if (Uri.TryCreate(target, UriKind.Absolute, out Uri? uri) && !string.IsNullOrWhiteSpace(uri.Host))
            {
                host = uri.Host;
                port = uri.Port > 0 ? uri.Port : 80;
                relativePath = string.IsNullOrEmpty(uri.PathAndQuery) ? "/" : uri.PathAndQuery;
            }
            else
            {
                string? hostHeader = lines
                    .Skip(1)
                    .FirstOrDefault(l => l.StartsWith("Host:", StringComparison.OrdinalIgnoreCase));
                if (hostHeader is null ||
                    !TryParseHostPort(hostHeader[5..].Trim(), 80, out host, out port))
                {
                    await WriteHttpStatusAsync(clientStream, "400 Bad Request", ct).ConfigureAwait(false);
                    return;
                }
                relativePath = target;
            }

            Socket? remoteSocket;
            try
            {
                remoteSocket = await _connector.ConnectAsync(
                    host,
                    port,
                    _options.LocalBindIp,
                    _options.DnsServers,
                    _options.FallbackDns,
                    _options.UseBoundDns,
                    _options.ConnectTimeoutMs,
                    ct,
                    _options.InterfaceIndex).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await WriteHttpStatusAsync(clientStream, "502 Bad Gateway", ct).ConfigureAwait(false);
                EmitLog(LogLevelKind.Warning, "HTTP", $"{method} failed {host}:{port} -> {ex.Message}", host);
                return;
            }

            using (remoteSocket)
            using (var remoteStream = new NetworkStream(remoteSocket, ownsSocket: false))
            {
                // Susun ulang header untuk upstream server (hapus Proxy-Connection)
                var sb = new StringBuilder(headerText.Length + 32);
                sb.Append(method).Append(' ').Append(relativePath).Append(' ').Append(version).Append("\r\n");
                for (int i = 1; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (line.StartsWith("Proxy-Connection:", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    sb.Append(line).Append("\r\n");
                }
                sb.Append("\r\n");

                byte[] rewrittenHeader = Encoding.ASCII.GetBytes(sb.ToString());
                await remoteStream.WriteAsync(rewrittenHeader, ct).ConfigureAwait(false);
                _counters.AddBytesSent(rewrittenHeader.Length);

                if (extraBodyLength > 0)
                {
                    await remoteStream.WriteAsync(
                        rawBlock.AsMemory(headerEndIndex + 4, extraBodyLength), ct).ConfigureAwait(false);
                    _counters.AddBytesSent(extraBodyLength);
                }

                _counters.OnConnectionOpened(host);
                if (_options.LogIndividualConnections)
                {
                    EmitLog(LogLevelKind.Traffic, "HTTP", $"{method} {host}:{port}{relativePath} via {_options.LocalBindIp}", host);
                }

                try
                {
                    await RelayBidirectionalAsync(clientStream, remoteStream, ct).ConfigureAwait(false);
                }
                finally
                {
                    _counters.OnConnectionClosed();
                }
            }
        }
    }

    private async Task RelayBidirectionalAsync(Stream clientStream, Stream remoteStream, CancellationToken ct)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<bool> c2r = PumpAsync(clientStream, remoteStream, isUpload: true, linkedCts.Token);
        Task<bool> r2c = PumpAsync(remoteStream, clientStream, isUpload: false, linkedCts.Token);

        Task<bool> first = await Task.WhenAny(c2r, r2c).ConfigureAwait(false);
        if (first.IsCompletedSuccessfully && first.Result)
        {
            // Beri waktu sisi lawan menyelesaikan sisa data saat terjadi TCP half-close (FIN satu arah)
            linkedCts.CancelAfter(TimeSpan.FromSeconds(5));
        }
        else
        {
            linkedCts.Cancel();
        }

        try
        {
            await Task.WhenAll(c2r, r2c).ConfigureAwait(false);
        }
        catch
        {
            // Abaikan error normal saat salah satu sisi menutup koneksi
        }
    }

    private async Task<bool> PumpAsync(Stream source, Stream destination, bool isUpload, CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(RelayBufferSize);
        bool cleanEof = false;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int bytesRead = await source.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (bytesRead <= 0)
                {
                    cleanEof = true;
                    TryShutdownSend(destination);
                    break;
                }

                await destination.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                if (isUpload)
                {
                    _counters.AddBytesSent(bytesRead);
                }
                else
                {
                    _counters.AddBytesReceived(bytesRead);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Berhenti normal
        }
        catch (IOException)
        {
            // Stream ditutup
        }
        catch (SocketException)
        {
            // Soket ditutup
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return cleanEof;
    }

    private static void TryShutdownSend(Stream destination)
    {
        if (destination is NetworkStream ns)
        {
            try
            {
                ns.Socket.Shutdown(SocketShutdown.Send);
            }
            catch
            {
                // Abaikan jika soket sudah ditutup
            }
        }
    }

    public static string BuildPacScript(int port) =>
        "function FindProxyForURL(url, host) {\n" +
        "  if (isPlainHostName(host) || host === \"127.0.0.1\" || host === \"localhost\" || host === \"::1\" || host === \"[::1]\") {\n" +
        "    return \"DIRECT\";\n" +
        "  }\n" +
        $"  return \"SOCKS5 127.0.0.1:{port}\";\n" +
        "}\n";

    private static bool IsPacRequest(string method, string target)
    {
        if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(target, PacPath, StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith(PacPath + "?", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (Uri.TryCreate(target, UriKind.Absolute, out Uri? uri) &&
            (string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)) &&
            string.Equals(uri.AbsolutePath, PacPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private async Task ServePacFileAsync(NetworkStream clientStream, string method, CancellationToken ct)
    {
        int pacPort = ActualPort > 0 ? ActualPort : _options.LocalPort;
        byte[] body = Encoding.ASCII.GetBytes(BuildPacScript(pacPort));
        string header =
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: application/x-ns-proxy-autoconfig\r\n" +
            "Cache-Control: no-store, no-cache, must-revalidate, max-age=0\r\n" +
            "Pragma: no-cache\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Connection: close\r\n\r\n";

        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
        await clientStream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        if (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
        {
            await clientStream.WriteAsync(body, ct).ConfigureAwait(false);
        }

        EmitLog(LogLevelKind.Info, "PAC", $"Served {PacPath} -> SOCKS5 127.0.0.1:{pacPort}");
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read <= 0)
            {
                return false;
            }
            offset += read;
        }
        return true;
    }

    private static async Task<(byte[] Data, int HeaderEndIndex)> ReadHttpHeaderBlockAsync(
        Stream stream,
        byte firstByte,
        CancellationToken ct)
    {
        using var ms = new MemoryStream(1024);
        ms.WriteByte(firstByte);

        byte[] chunk = new byte[2048];
        while (ms.Length < MaxHttpHeaderBytes)
        {
            byte[] current = ms.GetBuffer();
            int len = (int)ms.Length;
            int idx = FindHeaderTerminator(current.AsSpan(0, len));
            if (idx >= 0)
            {
                return (ms.ToArray(), idx);
            }

            int read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read <= 0)
            {
                return (Array.Empty<byte>(), -1);
            }
            ms.Write(chunk, 0, read);
        }

        return (Array.Empty<byte>(), -1);
    }

    private static int FindHeaderTerminator(ReadOnlySpan<byte> data)
    {
        for (int i = 0; i <= data.Length - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
            {
                return i;
            }
        }
        return -1;
    }

    private static Task SendSocks5ReplyAsync(Stream stream, byte replyCode, CancellationToken ct)
    {
        byte[] reply = [0x05, replyCode, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        return stream.WriteAsync(reply, ct).AsTask();
    }

    private static Task WriteHttpStatusAsync(Stream stream, string status, CancellationToken ct)
    {
        byte[] bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        return stream.WriteAsync(bytes, ct).AsTask();
    }

    public static bool TryParseHostPort(string input, int defaultPort, out string host, out int port)
    {
        host = string.Empty;
        port = defaultPort;

        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string trimmed = input.Trim();
        if (trimmed.Any(char.IsWhiteSpace))
        {
            return false;
        }

        // Alamat IPv6 dengan kurung siku: [::1] atau [::1]:8443
        if (trimmed.StartsWith('['))
        {
            int closeIdx = trimmed.IndexOf(']');
            if (closeIdx < 2)
            {
                return false;
            }

            string inner = trimmed[1..closeIdx];
            string rest = trimmed[(closeIdx + 1)..];
            if (string.IsNullOrWhiteSpace(inner))
            {
                return false;
            }

            if (rest.Length == 0)
            {
                host = inner;
                port = defaultPort;
                return true;
            }

            if (rest[0] == ':' &&
                int.TryParse(rest[1..], out int v6Port) &&
                v6Port is >= 1 and <= 65535)
            {
                host = inner;
                port = v6Port;
                return true;
            }

            return false;
        }

        int colonCount = trimmed.Count(c => c == ':');
        if (colonCount == 0)
        {
            host = trimmed;
            port = defaultPort;
            return true;
        }

        if (colonCount == 1)
        {
            int colonIdx = trimmed.IndexOf(':');
            string hostPart = trimmed[..colonIdx];
            string portPart = trimmed[(colonIdx + 1)..];

            if (string.IsNullOrWhiteSpace(hostPart) ||
                !int.TryParse(portPart, out int parsedPort) ||
                parsedPort is < 1 or > 65535)
            {
                return false;
            }

            host = hostPart;
            port = parsedPort;
            return true;
        }

        // IPv6 literal tanpa kurung siku dan tanpa port
        if (IPAddress.TryParse(trimmed, out _))
        {
            host = trimmed;
            port = defaultPort;
            return true;
        }

        return false;
    }

    private void EmitLog(LogLevelKind level, string protocol, string message, string targetHost = "")
    {
        _logCallback?.Invoke(new TrafficLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Level = level,
            Protocol = protocol,
            RuleName = _options.RuleName,
            AdapterName = _options.AdapterName,
            TargetHost = targetHost,
            Message = message
        });
    }
}
