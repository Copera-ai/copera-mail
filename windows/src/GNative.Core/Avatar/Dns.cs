using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace GNative.Core.Avatar;

/// <summary>Failure to query DNS (distinct from "does not exist", which is an empty list): no server configured, no answer in time, or an invalid answer.</summary>
public sealed class DnsException : Exception
{
    public DnsException()
        : base("DNS query failed.")
    {
    }

    public DnsException(string message)
        : base(message)
    {
    }

    public DnsException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Resolves TXT records.</summary>
public interface IDnsResolving
{
    /// <summary>The TXT records of <paramref name="name"/> (the strings of each record joined). A missing name or no TXT gives an empty list.</summary>
    /// <exception cref="DnsException">The query failed.</exception>
    Task<IReadOnlyList<string>> TxtAsync(string name, CancellationToken cancellationToken = default);
}

/// <summary>A DNS server (IP literal and port).</summary>
public sealed record DnsServer(string Host, ushort Port = 53);

/// <summary>One query/answer exchange with a server, over UDP or TCP. Injectable so the logic is testable without sockets.</summary>
public interface IDnsTransport
{
    /// <summary>Sends <paramref name="query"/> (without the TCP length prefix) and returns the answer (without it either).</summary>
    /// <exception cref="DnsException">The exchange failed.</exception>
    Task<byte[]> ExchangeAsync(byte[] query, DnsServer server, bool tcp, CancellationToken cancellationToken);
}

/// <summary>The system resolver: queries the servers the machine already uses; no third-party DNS. UDP with fallback to TCP.</summary>
public sealed class SystemDns : IDnsResolving
{
    /// <summary>Default deadline of one exchange.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

    private readonly IReadOnlyList<DnsServer> _servers;
    private readonly TimeSpan _timeout;
    private readonly IDnsTransport _transport;

    public SystemDns(IReadOnlyList<DnsServer> servers, TimeSpan? timeout = null, IDnsTransport? transport = null)
    {
        _servers = servers;
        _timeout = timeout ?? DefaultTimeout;
        _transport = transport ?? new NetworkDnsTransport();
    }

    /// <summary>Servers of the machine's network interfaces (scoped IPv6 link-local addresses are skipped).</summary>
    public static SystemDns FromSystem(TimeSpan? timeout = null)
    {
        var servers = new List<DnsServer>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                foreach (var address in adapter.GetIPProperties().DnsAddresses)
                {
                    var server = new DnsServer(address.ToString());
                    if (!address.IsIPv6LinkLocal && !servers.Contains(server))
                    {
                        servers.Add(server);
                    }
                }
            }
        }
        catch (NetworkInformationException)
        {
            // No readable adapter list: no servers, and every lookup fails cleanly.
        }

        return new SystemDns(servers, timeout);
    }

    public async Task<IReadOnlyList<string>> TxtAsync(string name, CancellationToken cancellationToken = default)
    {
        foreach (var server in _servers)
        {
            var txts = await QueryAsync(server, name, cancellationToken).ConfigureAwait(false);
            if (txts is not null)
            {
                return txts;
            }
        }

        throw new DnsException();
    }

    private async Task<IReadOnlyList<string>?> QueryAsync(DnsServer server, string name, CancellationToken cancellationToken)
    {
        var id = (ushort)System.Security.Cryptography.RandomNumberGenerator.GetInt32(0x10000);
        if (DnsWire.BuildQuery(id, name) is not { } query)
        {
            return null;
        }

        if (await WithDeadlineAsync(token => _transport.ExchangeAsync(query, server, tcp: false, token), cancellationToken).ConfigureAwait(false) is not { } udp
            || DnsWire.ParseResponse(udp, id) is not { } parsed)
        {
            return null;
        }

        if (!parsed.Truncated)
        {
            return parsed.Txts;
        }

        if (await WithDeadlineAsync(token => _transport.ExchangeAsync(query, server, tcp: true, token), cancellationToken).ConfigureAwait(false) is not { } tcp
            || DnsWire.ParseResponse(tcp, id) is not { } full)
        {
            return null;
        }

        return full.Txts;
    }

    /// <summary>The result of <paramref name="work"/>, or null if it fails or does not finish within the timeout. The caller's cancellation is not swallowed.</summary>
    private async Task<byte[]?> WithDeadlineAsync(Func<CancellationToken, Task<byte[]>> work, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_timeout);
        try
        {
            return await work(deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (DnsException)
        {
            return null;
        }
    }
}

/// <summary>The real transport, on plain sockets.</summary>
public sealed class NetworkDnsTransport : IDnsTransport
{
    public async Task<byte[]> ExchangeAsync(byte[] query, DnsServer server, bool tcp, CancellationToken cancellationToken)
    {
        if (!IPAddress.TryParse(server.Host, out var address))
        {
            throw new DnsException();
        }

        try
        {
            using var socket = new Socket(address.AddressFamily, tcp ? SocketType.Stream : SocketType.Dgram, tcp ? ProtocolType.Tcp : ProtocolType.Udp);
            await socket.ConnectAsync(new IPEndPoint(address, server.Port), cancellationToken).ConfigureAwait(false);
            if (!tcp)
            {
                await socket.SendAsync(query, SocketFlags.None, cancellationToken).ConfigureAwait(false);
                var datagram = new byte[65_535];
                var received = await socket.ReceiveAsync(datagram, SocketFlags.None, cancellationToken).ConfigureAwait(false);
                return datagram[..received];
            }

            var framed = new byte[query.Length + 2];
            framed[0] = (byte)(query.Length >> 8);
            framed[1] = (byte)(query.Length & 0xFF);
            query.CopyTo(framed, 2);
            await socket.SendAsync(framed, SocketFlags.None, cancellationToken).ConfigureAwait(false);
            var prefix = await ReadExactlyAsync(socket, 2, cancellationToken).ConfigureAwait(false);
            return await ReadExactlyAsync(socket, (prefix[0] << 8) | prefix[1], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is SocketException or IOException or ObjectDisposedException)
        {
            throw new DnsException("DNS exchange failed.", error);
        }
    }

    private static async Task<byte[]> ReadExactlyAsync(Socket socket, int count, CancellationToken cancellationToken)
    {
        var buffer = new byte[count];
        var have = 0;
        while (have < count)
        {
            var read = await socket.ReceiveAsync(buffer.AsMemory(have), SocketFlags.None, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new DnsException();
            }

            have += read;
        }

        return buffer;
    }
}
