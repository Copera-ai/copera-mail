using System.Net;
using System.Net.Sockets;
using GNative.Core.Avatar;

namespace GNative.Core.Tests.Avatar;

// Ported from Tests/GNAvatarTests/DNSTransportTests.swift, plus local-socket tests of the real socket transport.
public class SystemDnsTests
{
    /// <summary>A scripted transport: each server answers with the given function per transport (UDP or TCP), without sockets.</summary>
    private sealed class ScriptedTransport(Dictionary<string, Func<byte[], bool, byte[]?>> replies) : IDnsTransport
    {
        private readonly List<string> _calls = [];

        public IReadOnlyList<string> Log
        {
            get
            {
                lock (_calls)
                {
                    return [.. _calls];
                }
            }
        }

        public async Task<byte[]> ExchangeAsync(byte[] query, DnsServer server, bool tcp, CancellationToken cancellationToken)
        {
            lock (_calls)
            {
                _calls.Add(server.Host + "/" + (tcp ? "tcp" : "udp"));
            }

            if (replies.TryGetValue(server.Host, out var reply) && reply(query, tcp) is { } answer)
            {
                return answer;
            }

            // A silent server: wait until the caller's timeout cancels this.
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            throw new DnsException();
        }
    }

    [Fact]
    public async Task TxtNxDomainAndFailure()
    {
        var good = new DnsServer("10.0.0.1");
        var transport = new ScriptedTransport(new()
        {
            ["10.0.0.1"] = (query, _) => DnsTestSupport.Answer(query, ["v=BIMI1; l=https://e.com/a.svg"]),
            ["10.0.0.2"] = (query, _) => DnsTestSupport.Answer(query, [], rcode: 3),
            ["10.0.0.3"] = (query, _) => DnsTestSupport.Answer(query, [], rcode: 2),
        });
        var dns = new SystemDns([good], TimeSpan.FromSeconds(2), transport);
        Assert.Equal(["v=BIMI1; l=https://e.com/a.svg"], await dns.TxtAsync("default._bimi.example.com"));

        var nx = new SystemDns([new DnsServer("10.0.0.2")], TimeSpan.FromSeconds(2), transport);
        Assert.Empty(await nx.TxtAsync("default._bimi.nope.com"));

        // A server that fails and then one that answers: uses the second. No answer at all: error.
        var fallback = new SystemDns([new DnsServer("10.0.0.3"), good], TimeSpan.FromSeconds(2), transport);
        Assert.Single(await fallback.TxtAsync("a.example.com"));
        var silent = new SystemDns([new DnsServer("10.0.0.9")], TimeSpan.FromMilliseconds(150), transport);
        await Assert.ThrowsAsync<DnsException>(() => silent.TxtAsync("a.example.com"));
        await Assert.ThrowsAsync<DnsException>(() => new SystemDns([], transport: transport).TxtAsync("a.example.com"));
    }

    [Fact]
    public async Task TruncatedUdpFallsBackToTcp()
    {
        var transport = new ScriptedTransport(new()
        {
            ["10.0.0.1"] = (query, tcp) =>
                tcp ? DnsTestSupport.Answer(query, ["v=BIMI1; l=https://big.example/l.svg"]) : DnsTestSupport.Answer(query, [], truncated: true),
        });
        var dns = new SystemDns([new DnsServer("10.0.0.1")], transport: transport);
        Assert.Equal(["v=BIMI1; l=https://big.example/l.svg"], await dns.TxtAsync("default._bimi.big.example"));
        Assert.Equal(["10.0.0.1/udp", "10.0.0.1/tcp"], transport.Log);
    }

    [Fact]
    public async Task CallerCancellationIsNotSwallowed()
    {
        var transport = new ScriptedTransport([]);
        var dns = new SystemDns([new DnsServer("10.0.0.9")], TimeSpan.FromSeconds(30), transport);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dns.TxtAsync("a.example.com", cancel.Token));
    }

    [Fact]
    public async Task SocketTransportExchangesOverUdpOnThisMachine()
    {
        using var server = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        server.Bind(new IPEndPoint(IPAddress.Parse("127.0.0.1"), 0));
        var port = (ushort)((IPEndPoint)server.LocalEndPoint!).Port;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serving = Task.Run(async () =>
        {
            var buffer = new byte[2048];
            var result = await server.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), deadline.Token);
            var answer = DnsTestSupport.Answer(buffer[..result.ReceivedBytes], ["v=BIMI1; l=https://udp.example/l.svg"]);
            await server.SendToAsync(answer, SocketFlags.None, result.RemoteEndPoint, deadline.Token);
        });
        var dns = new SystemDns([new DnsServer("127.0.0.1", port)], TimeSpan.FromSeconds(5));
        Assert.Equal(["v=BIMI1; l=https://udp.example/l.svg"], await dns.TxtAsync("default._bimi.udp.example", deadline.Token));
        await serving;
    }

    [Fact]
    public async Task SocketTransportExchangesOverTcpOnThisMachine()
    {
        using var listener = new TcpListener(IPAddress.Parse("127.0.0.1"), 0);
        listener.Start();
        var port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serving = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(deadline.Token);
            var stream = client.GetStream();
            var prefix = new byte[2];
            await stream.ReadExactlyAsync(prefix, deadline.Token);
            var query = new byte[(prefix[0] << 8) | prefix[1]];
            await stream.ReadExactlyAsync(query, deadline.Token);
            var answer = DnsTestSupport.Answer(query, ["v=BIMI1; l=https://tcp.example/l.svg"]);
            // Written in two pieces: the client must read until the whole message is in.
            var framed = new byte[answer.Length + 2];
            framed[0] = (byte)(answer.Length >> 8);
            framed[1] = (byte)(answer.Length & 0xFF);
            answer.CopyTo(framed, 2);
            await stream.WriteAsync(framed.AsMemory(0, 5), deadline.Token);
            await stream.FlushAsync(deadline.Token);
            await Task.Delay(50, deadline.Token);
            await stream.WriteAsync(framed.AsMemory(5), deadline.Token);
        });
        var query = DnsWire.BuildQuery(42, "default._bimi.tcp.example");
        var reply = await new NetworkDnsTransport().ExchangeAsync(query!, new DnsServer("127.0.0.1", port), tcp: true, deadline.Token);
        Assert.Equal(["v=BIMI1; l=https://tcp.example/l.svg"], DnsWire.ParseResponse(reply, 42)!.Txts);
        await serving;
    }

    [Fact]
    public async Task SocketTransportRefusesANonAddressHost()
    {
        await Assert.ThrowsAsync<DnsException>(() =>
            new NetworkDnsTransport().ExchangeAsync([1, 2], new DnsServer("dns.example"), tcp: false, CancellationToken.None));
    }
}
