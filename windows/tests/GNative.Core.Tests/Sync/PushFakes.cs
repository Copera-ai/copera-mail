using System.Threading.Channels;
using GNative.Core.Push;

namespace GNative.Core.Tests.Sync;

/// <summary>A relay connection the test feeds by hand.</summary>
internal sealed class SyncPushConnection : IPushConnection
{
    private readonly Channel<string> _feed = Channel.CreateUnbounded<string>();

    public void Feed(string frame) => _feed.Writer.TryWrite(frame);

    public void Drop(int? code) => _feed.Writer.TryComplete(new PushTransportException(new PushTransportFailure.Closed(code)));

    public async Task<string> ReceiveAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _feed.Reader.ReadAsync(cancellationToken);
        }
        catch (ChannelClosedException error) when (error.InnerException is PushTransportException transport)
        {
            throw transport;
        }
        catch (ChannelClosedException)
        {
            throw new PushTransportException(new PushTransportFailure.Closed(null));
        }
    }

    public Task SendAsync(string text, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task CloseAsync(int code)
    {
        Drop(code);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Accepts every connection and says "ready" at once.</summary>
internal sealed class SyncPushTransport : IPushTransport
{
    private readonly object _gate = new();
    private readonly List<SyncPushConnection> _connections = [];
    private readonly List<Uri> _urls = [];

    public IReadOnlyList<SyncPushConnection> Connections
    {
        get
        {
            lock (_gate)
            {
                return [.. _connections];
            }
        }
    }

    public IReadOnlyList<Uri> Urls
    {
        get
        {
            lock (_gate)
            {
                return [.. _urls];
            }
        }
    }

    public Task<IPushConnection> ConnectAsync(Uri url, string bearer, CancellationToken cancellationToken)
    {
        var connection = new SyncPushConnection();
        connection.Feed("{\"type\":\"ready\",\"protocol\":1}");
        lock (_gate)
        {
            _connections.Add(connection);
            _urls.Add(url);
        }

        return Task.FromResult<IPushConnection>(connection);
    }
}

/// <summary>A relay that refuses the first connections (403: the client stops for good), then accepts.</summary>
internal sealed class RefusingPushTransport : IPushTransport
{
    private readonly object _gate = new();
    private readonly int _refusals;
    private int _attempts;
    private int _accepted;

    public RefusingPushTransport(int refusals) => _refusals = refusals;

    public int Attempts
    {
        get
        {
            lock (_gate)
            {
                return _attempts;
            }
        }
    }

    public int Accepted
    {
        get
        {
            lock (_gate)
            {
                return _accepted;
            }
        }
    }

    public Task<IPushConnection> ConnectAsync(Uri url, string bearer, CancellationToken cancellationToken)
    {
        int attempt;
        lock (_gate)
        {
            attempt = ++_attempts;
        }

        if (attempt <= _refusals)
        {
            throw new PushTransportException(new PushTransportFailure.Rejected(403, null));
        }

        var connection = new SyncPushConnection();
        connection.Feed("{\"type\":\"ready\",\"protocol\":1}");
        lock (_gate)
        {
            _accepted++;
        }

        return Task.FromResult<IPushConnection>(connection);
    }
}
