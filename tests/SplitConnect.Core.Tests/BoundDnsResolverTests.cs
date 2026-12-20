using System.Net;
using SplitConnect.Core.Networking;
using Xunit;

namespace SplitConnect.Core.Tests;

public sealed class BoundDnsResolverTests
{
    [Fact]
    public void BuildQueryPacket_EncodesDomainLabelsAndHeaderCorrectly()
    {
        byte[] packet = BoundDnsResolver.BuildQueryPacket("api.ipify.org", 0x1A2B);

        Assert.True(packet.Length > 12);
        // Transaction ID
        Assert.Equal(0x1A, packet[0]);
        Assert.Equal(0x2B, packet[1]);
        // Flags RD=1 (0x0100)
        Assert.Equal(0x01, packet[2]);
        Assert.Equal(0x00, packet[3]);
        // QDCOUNT = 1
        Assert.Equal(0x00, packet[4]);
        Assert.Equal(0x01, packet[5]);
        // Label pertama: "api" (panjang 3)
        Assert.Equal(3, packet[12]);
        Assert.Equal((byte)'a', packet[13]);
        Assert.Equal((byte)'p', packet[14]);
        Assert.Equal((byte)'i', packet[15]);
    }

    [Fact]
    public void TryParseFirstIPv4Answer_ParsesCompressedARecord()
    {
        // Bangun respon DNS valid untuk "example.com" -> 93.184.216.34 (TTL 120)
        ushort txId = 0x4242;
        byte[] query = BoundDnsResolver.BuildQueryPacket("example.com", txId);

        using var ms = new MemoryStream();
        // Header: txId, flags=0x8180 (response, no error), qd=1, an=1, ns=0, ar=0
        ms.Write([0x42, 0x42, 0x81, 0x80, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00]);
        // Salin Question section dari query (mulai byte 12)
        ms.Write(query, 12, query.Length - 12);
        // Answer section: compression pointer ke offset 12 (0xC00C), TYPE=A (1), CLASS=IN (1), TTL=120, RDLENGTH=4, IP
        ms.Write([
            0xC0, 0x0C,
            0x00, 0x01,
            0x00, 0x01,
            0x00, 0x00, 0x00, 0x78,
            0x00, 0x04,
            93, 184, 216, 34
        ]);

        bool parsed = BoundDnsResolver.TryParseFirstIPv4Answer(ms.ToArray(), txId, out IPAddress? ip, out int ttl);

        Assert.True(parsed);
        Assert.Equal(IPAddress.Parse("93.184.216.34"), ip);
        Assert.Equal(120, ttl);
    }

    [Fact]
    public void TryParseFirstIPv4Answer_RejectsMismatchedTxIdOrErrorRcode()
    {
        byte[] nxDomain = [0x11, 0x22, 0x81, 0x83, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.False(BoundDnsResolver.TryParseFirstIPv4Answer(nxDomain, 0x1122, out _, out _));
        Assert.False(BoundDnsResolver.TryParseFirstIPv4Answer(nxDomain, 0x9999, out _, out _));
    }

    [Fact]
    public async Task ResolveIPv4Async_ReturnsLiteralAddressImmediately()
    {
        var resolver = new BoundDnsResolver();
        DnsResolutionResult result = await resolver.ResolveIPv4Async(
            "1.1.1.1",
            IPAddress.Loopback,
            Array.Empty<string>());

        Assert.Equal(IPAddress.Parse("1.1.1.1"), result.Address);
        Assert.Equal("literal", result.DnsServerUsed);
        Assert.False(result.FromCache);
    }

    [Fact]
    public void BuildCacheKey_DiffersWhenDnsServersChange()
    {
        IPAddress bindIp = IPAddress.Parse("192.168.18.122");
        string key1 = BoundDnsResolver.BuildCacheKey(bindIp, 2, [IPAddress.Parse("1.1.1.1"), IPAddress.Parse("8.8.8.8")], "example.com");
        string key2 = BoundDnsResolver.BuildCacheKey(bindIp, 2, [IPAddress.Parse("9.9.9.9"), IPAddress.Parse("1.1.1.1")], "example.com");

        Assert.NotEqual(key1, key2);
    }

    [Fact]
    public void IsExpectedDnsSender_ValidatesServerIpAndPort53()
    {
        IPAddress expected = IPAddress.Parse("1.1.1.1");
        Assert.True(BoundDnsResolver.IsExpectedDnsSender(new IPEndPoint(expected, 53), expected));
        Assert.False(BoundDnsResolver.IsExpectedDnsSender(new IPEndPoint(IPAddress.Parse("8.8.8.8"), 53), expected));
        Assert.False(BoundDnsResolver.IsExpectedDnsSender(new IPEndPoint(expected, 5353), expected));
        Assert.False(BoundDnsResolver.IsExpectedDnsSender(null, expected));
    }
}
