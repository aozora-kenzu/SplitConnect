using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SplitConnect.Core.Networking;

/// <summary>
/// Hasil resolusi DNS beserta server DNS yang berhasil menjawab.
/// </summary>
public sealed record DnsResolutionResult(IPAddress Address, string DnsServerUsed, bool FromCache);

/// <summary>
/// Resolver DNS murni C# (RFC 1035) yang mengikat soket UDP ke IP lokal adapter tertentu
/// agar query DNS keluar lewat antarmuka target tanpa DNS leak.
/// </summary>
public sealed class BoundDnsResolver
{
    private sealed record CacheEntry(IPAddress Address, string DnsServerUsed, DateTimeOffset ExpiresAtUtc);

    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);

    public void ClearCache() => _cache.Clear();

    /// <summary>
    /// Menyelesaikan hostname menjadi alamat IPv4 dengan mengikat query UDP/53 ke localBindIp dan interfaceIndex.
    /// </summary>
    public async Task<DnsResolutionResult> ResolveIPv4Async(
        string host,
        IPAddress localBindIp,
        IReadOnlyList<string> preferredDnsServers,
        string fallbackDns = "1.1.1.1",
        bool useBoundDns = true,
        int timeoutMs = 4000,
        int interfaceIndex = 0,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new ArgumentException("Hostname cannot be empty.", nameof(host));
        }

        string trimmedHost = host.Trim().TrimEnd('.');

        // Jika sudah berupa IPv4 literal, langsung kembalikan tanpa query DNS
        if (IPAddress.TryParse(trimmedHost, out IPAddress? literal) &&
            literal.AddressFamily == AddressFamily.InterNetwork)
        {
            return new DnsResolutionResult(literal, "literal", false);
        }

        if (!useBoundDns)
        {
            IPAddress[] sysAddresses = await Dns.GetHostAddressesAsync(trimmedHost, ct).ConfigureAwait(false);
            IPAddress? ipv4 = sysAddresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (ipv4 is null)
            {
                throw new SocketException((int)SocketError.HostNotFound);
            }
            return new DnsResolutionResult(ipv4, "system", false);
        }

        // Susun daftar kandidat server DNS (DNS adapter -> fallback user -> 1.1.1.1 -> 8.8.8.8)
        var candidates = new List<IPAddress>();
        void AddCandidate(string? ipText)
        {
            if (!string.IsNullOrWhiteSpace(ipText) &&
                IPAddress.TryParse(ipText.Trim(), out IPAddress? ip) &&
                ip.AddressFamily == AddressFamily.InterNetwork &&
                !IPAddress.IsLoopback(ip) &&
                !candidates.Contains(ip))
            {
                candidates.Add(ip);
            }
        }

        foreach (string dns in preferredDnsServers)
        {
            AddCandidate(dns);
        }
        AddCandidate(fallbackDns);
        AddCandidate("1.1.1.1");
        AddCandidate("8.8.8.8");

        string cacheKey = BuildCacheKey(localBindIp, interfaceIndex, candidates, trimmedHost);
        if (_cache.TryGetValue(cacheKey, out CacheEntry? cached) && cached.ExpiresAtUtc > DateTimeOffset.UtcNow)
        {
            return new DnsResolutionResult(cached.Address, cached.DnsServerUsed, true);
        }

        Exception? lastError = null;
        foreach (IPAddress dnsIp in candidates)
        {
            try
            {
                (IPAddress resolved, int ttlSeconds) = await QueryUdpDnsAAsync(
                    trimmedHost,
                    localBindIp,
                    interfaceIndex,
                    dnsIp,
                    timeoutMs,
                    ct).ConfigureAwait(false);

                int clampedTtl = Math.Clamp(ttlSeconds, 30, 300);
                _cache[cacheKey] = new CacheEntry(
                    resolved,
                    dnsIp.ToString(),
                    DateTimeOffset.UtcNow.AddSeconds(clampedTtl));

                return new DnsResolutionResult(resolved, dnsIp.ToString(), false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        throw new InvalidOperationException(
            $"Bound DNS resolution failed for '{trimmedHost}' via {localBindIp}: {lastError?.Message ?? "no response"}",
            lastError);
    }

    private static async Task<(IPAddress Address, int TtlSeconds)> QueryUdpDnsAAsync(
        string host,
        IPAddress localBindIp,
        int interfaceIndex,
        IPAddress dnsServerIp,
        int timeoutMs,
        CancellationToken ct)
    {
        ushort txId = (ushort)Random.Shared.Next(1, 65535);
        byte[] query = BuildQueryPacket(host, txId);

        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        BoundSocketConnector.TryBindToInterface(socket, localBindIp, interfaceIndex);

        var remoteEp = new IPEndPoint(dnsServerIp, 53);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        await socket.SendToAsync(query, SocketFlags.None, remoteEp, timeoutCts.Token).ConfigureAwait(false);

        byte[] buffer = new byte[1024];
        while (!timeoutCts.IsCancellationRequested)
        {
            SocketReceiveFromResult result = await socket.ReceiveFromAsync(
                buffer,
                SocketFlags.None,
                new IPEndPoint(IPAddress.Any, 0),
                timeoutCts.Token).ConfigureAwait(false);

            // Abaikan paket spoof dari endpoint selain server DNS tujuan:53
            if (!IsExpectedDnsSender(result.RemoteEndPoint, dnsServerIp, 53))
            {
                continue;
            }

            if (result.ReceivedBytes < 2 || ReadUInt16BE(buffer, 0) != txId)
            {
                continue;
            }

            if (TryParseFirstIPv4Answer(buffer.AsSpan(0, result.ReceivedBytes), txId, out IPAddress? resolved, out int ttl) &&
                resolved is not null)
            {
                return (resolved, ttl);
            }

            throw new InvalidOperationException($"DNS server {dnsServerIp} returned no IPv4 A record for '{host}'.");
        }

        throw new TimeoutException($"DNS server {dnsServerIp} timed out resolving '{host}'.");
    }

    internal static string BuildCacheKey(
        IPAddress localBindIp,
        int interfaceIndex,
        IEnumerable<IPAddress> dnsCandidates,
        string trimmedHost) =>
        $"{localBindIp}|{interfaceIndex}|{string.Join(",", dnsCandidates)}|{trimmedHost}";

    internal static bool IsExpectedDnsSender(EndPoint? actual, IPAddress expectedDnsIp, int expectedPort = 53) =>
        actual is IPEndPoint ep && ep.Address.Equals(expectedDnsIp) && ep.Port == expectedPort;

    /// <summary>
    /// Menyusun paket query DNS standar RFC 1035 untuk record tipe A (IPv4).
    /// </summary>
    public static byte[] BuildQueryPacket(string host, ushort transactionId)
    {
        string[] labels = host.Trim().TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length == 0)
        {
            throw new ArgumentException("Invalid DNS hostname.", nameof(host));
        }

        using var ms = new MemoryStream(64);
        // Header 12 byte
        WriteUInt16BE(ms, transactionId);
        WriteUInt16BE(ms, 0x0100); // Standard query, RD=1
        WriteUInt16BE(ms, 1);      // QDCOUNT = 1
        WriteUInt16BE(ms, 0);      // ANCOUNT = 0
        WriteUInt16BE(ms, 0);      // NSCOUNT = 0
        WriteUInt16BE(ms, 0);      // ARCOUNT = 0

        // Question section
        foreach (string label in labels)
        {
            byte[] ascii = Encoding.ASCII.GetBytes(label);
            if (ascii.Length is 0 or > 63)
            {
                throw new ArgumentException($"Invalid DNS label length in '{host}'.", nameof(host));
            }
            ms.WriteByte((byte)ascii.Length);
            ms.Write(ascii, 0, ascii.Length);
        }

        ms.WriteByte(0x00);        // Root terminator
        WriteUInt16BE(ms, 0x0001); // QTYPE = A
        WriteUInt16BE(ms, 0x0001); // QCLASS = IN

        return ms.ToArray();
    }

    /// <summary>
    /// Mem-parsing paket respon DNS RFC 1035 dan mengekstrak alamat IPv4 (A record) pertama.
    /// </summary>
    public static bool TryParseFirstIPv4Answer(
        ReadOnlySpan<byte> packet,
        ushort expectedTxId,
        out IPAddress? address,
        out int ttlSeconds)
    {
        address = null;
        ttlSeconds = 60;

        if (packet.Length < 12)
        {
            return false;
        }

        ushort txId = ReadUInt16BE(packet, 0);
        if (txId != expectedTxId)
        {
            return false;
        }

        ushort flags = ReadUInt16BE(packet, 2);
        bool isResponse = (flags & 0x8000) != 0;
        int rcode = flags & 0x000F;
        if (!isResponse || rcode != 0)
        {
            return false;
        }

        ushort qdCount = ReadUInt16BE(packet, 4);
        ushort anCount = ReadUInt16BE(packet, 6);
        if (anCount == 0)
        {
            return false;
        }

        int offset = 12;

        // Lewati seluruh Question section
        for (int i = 0; i < qdCount; i++)
        {
            if (!TrySkipDnsName(packet, ref offset) || offset + 4 > packet.Length)
            {
                return false;
            }
            offset += 4; // QTYPE + QCLASS
        }

        // Pindai Answer section untuk mencari A record (TYPE=1, CLASS=1, RDLENGTH=4)
        for (int i = 0; i < anCount; i++)
        {
            if (!TrySkipDnsName(packet, ref offset) || offset + 10 > packet.Length)
            {
                return false;
            }

            ushort recordType = ReadUInt16BE(packet, offset);
            ushort recordClass = ReadUInt16BE(packet, offset + 2);
            int ttl = (int)ReadUInt32BE(packet, offset + 4);
            ushort rdLength = ReadUInt16BE(packet, offset + 8);
            offset += 10;

            if (offset + rdLength > packet.Length)
            {
                return false;
            }

            if (recordType == 1 && recordClass == 1 && rdLength == 4)
            {
                address = new IPAddress(packet.Slice(offset, 4));
                ttlSeconds = ttl > 0 ? ttl : 60;
                return true;
            }

            offset += rdLength;
        }

        return false;
    }

    private static bool TrySkipDnsName(ReadOnlySpan<byte> packet, ref int offset)
    {
        int safety = 0;
        while (offset < packet.Length && safety++ < 128)
        {
            byte len = packet[offset];
            if (len == 0)
            {
                offset++;
                return true;
            }

            // Compression pointer (2 bit paling kiri = 11)
            if ((len & 0xC0) == 0xC0)
            {
                if (offset + 2 > packet.Length)
                {
                    return false;
                }
                offset += 2;
                return true;
            }

            offset += 1 + len;
        }
        return false;
    }

    private static void WriteUInt16BE(Stream stream, ushort value)
    {
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)(value & 0xFF));
    }

    private static ushort ReadUInt16BE(ReadOnlySpan<byte> data, int offset) =>
        (ushort)((data[offset] << 8) | data[offset + 1]);

    private static uint ReadUInt32BE(ReadOnlySpan<byte> data, int offset) =>
        ((uint)data[offset] << 24) |
        ((uint)data[offset + 1] << 16) |
        ((uint)data[offset + 2] << 8) |
        data[offset + 3];
}
