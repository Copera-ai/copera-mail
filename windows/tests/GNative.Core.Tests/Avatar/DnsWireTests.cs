using System.Text;
using GNative.Core.Avatar;

namespace GNative.Core.Tests.Avatar;

// Ported from Tests/GNAvatarTests/AvatarUnitTests.swift (DNSWireTests).
public class DnsWireTests
{
    /// <summary>An answer with TXT records of several strings, using a compression pointer for the name.</summary>
    private static byte[] Response(ushort id, string name, string[][] txts, byte flags = 0, byte rcode = 0)
    {
        var output = new List<byte> { (byte)(id >> 8), (byte)(id & 0xFF), (byte)(0x81 | flags), (byte)(0x80 | rcode), 0, 1, 0, (byte)txts.Length, 0, 0, 0, 0 };
        var query = DnsWire.BuildQuery(id, name);
        Assert.NotNull(query);
        output.AddRange(query[12..]);
        foreach (var strings in txts)
        {
            output.AddRange([0xC0, 0x0C, 0, 16, 0, 1, 0, 0, 0, 60]);
            var rdata = strings.SelectMany(s => new[] { (byte)Encoding.UTF8.GetByteCount(s) }.Concat(Encoding.UTF8.GetBytes(s))).ToArray();
            output.AddRange([(byte)(rdata.Length >> 8), (byte)(rdata.Length & 0xFF)]);
            output.AddRange(rdata);
        }

        return [.. output];
    }

    [Fact]
    public void QueryAndResponseRoundtrip()
    {
        var query = DnsWire.BuildQuery(7, "default._bimi.example.com");
        Assert.NotNull(query);
        Assert.Equal(new byte[] { 0, 7 }, query[..2]);
        Assert.Equal(1, query[^1]);
        var answer = Response(7, "default._bimi.example.com", [["v=BIMI1; l=https://e", "x.com/l.svg"]]);
        var parsed = DnsWire.ParseResponse(answer, 7);
        Assert.NotNull(parsed);
        Assert.Equal(["v=BIMI1; l=https://ex.com/l.svg"], parsed.Txts);
        Assert.False(parsed.Truncated);
        // Another id, NXDOMAIN, SERVFAIL and garbage.
        Assert.Null(DnsWire.ParseResponse(answer, 8));
        Assert.Empty(DnsWire.ParseResponse(Response(7, "a.b", [], rcode: 3), 7)!.Txts);
        Assert.Null(DnsWire.ParseResponse(Response(7, "a.b", [], rcode: 2), 7));
        Assert.Null(DnsWire.ParseResponse(answer[..20], 7));
        Assert.Null(DnsWire.BuildQuery(1, "a..b"));
    }

    [Fact]
    public void ResolvConf()
    {
        var servers = DnsWire.ParseResolvConf("# c\nsearch lan\nnameserver 192.168.1.1\nnameserver fe80::1%en0\nnameserver 2001:db8::1\n");
        Assert.Equal([new DnsServer("192.168.1.1"), new DnsServer("2001:db8::1")], servers);
        // Short legacy spellings are not addresses, and neither are names.
        Assert.Empty(DnsWire.ParseResolvConf("nameserver 1\nnameserver 127.1\nnameserver dns.example\nnameserver"));
    }

    [Fact]
    public void PublicAddresses()
    {
        foreach (var ip in new[] { "8.8.8.8", "1.1.1.1", "2606:4700::1111", "::ffff:8.8.8.8" })
        {
            Assert.True(IPAddressCheck.IsPublicLiteral(ip), ip);
        }

        string[] nonPublic =
        [
            "127.0.0.1", "10.0.0.5", "192.168.1.1", "172.16.0.1", "169.254.1.1", "100.64.0.1", "0.0.0.0", "224.0.0.1", "255.255.255.255",
            "::1", "fe80::1", "fd00::1", "::ffff:10.0.0.1", "2001:db8::1", "[::1]",
        ];
        foreach (var ip in nonPublic)
        {
            Assert.False(IPAddressCheck.IsPublicLiteral(ip), ip);
        }

        Assert.Null(IPAddressCheck.IsPublicLiteral("example.com"));
    }

    [Fact]
    public void Sniffing()
    {
        Assert.Equal("png", ImageSniffer.ExtensionFor([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x78]));
        Assert.Equal("jpg", ImageSniffer.ExtensionFor([0xFF, 0xD8, 0xFF, 0xE0, 0, 0]));
        Assert.Equal("gif", ImageSniffer.ExtensionFor("GIF89a.."u8));
        Assert.Equal("webp", ImageSniffer.ExtensionFor("RIFF\0\0\0\0WEBPVP8 "u8));
        Assert.Equal("ico", ImageSniffer.ExtensionFor([0, 0, 1, 0, 1, 0, 16, 16]));
        Assert.Null(ImageSniffer.ExtensionFor("<html>"u8));
        Assert.Null(ImageSniffer.ExtensionFor("<svg xmlns=\"\">"u8));
        Assert.Null(ImageSniffer.ExtensionFor([]));
    }
}
