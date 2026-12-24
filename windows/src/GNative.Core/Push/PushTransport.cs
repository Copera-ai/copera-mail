namespace GNative.Core.Push;

/// <summary>How a connection attempt or an open connection ended.</summary>
public abstract record PushTransportFailure
{
    private PushTransportFailure()
    {
    }

    /// <summary>The handshake answered with an HTTP error (401, 429, 503...).</summary>
    public sealed record Rejected(int Status, TimeSpan? RetryAfter) : PushTransportFailure;

    /// <summary>The peer (or the local side) closed the socket; <paramref name="Code"/> is the WebSocket close code when there was one.</summary>
    public sealed record Closed(int? Code) : PushTransportFailure;

    public sealed record Network(string Message) : PushTransportFailure;
}

public sealed class PushTransportException : Exception
{
    public PushTransportException(PushTransportFailure failure)
        : base(Describe(failure))
    {
        Failure = failure;
    }

    public PushTransportException()
        : this(new PushTransportFailure.Network("transport failure"))
    {
    }

    public PushTransportException(string message)
        : this(new PushTransportFailure.Network(message))
    {
    }

    public PushTransportException(string message, Exception innerException)
        : base(message, innerException)
    {
        Failure = new PushTransportFailure.Network(message);
    }

    public PushTransportFailure Failure { get; }

    private static string Describe(PushTransportFailure failure) => failure switch
    {
        PushTransportFailure.Rejected r => $"The relay refused the handshake (HTTP {r.Status}).",
        PushTransportFailure.Closed c => c.Code is { } code ? $"The connection closed (code {code})." : "The connection closed.",
        PushTransportFailure.Network n => n.Message,
        _ => "Push transport failure.",
    };
}

/// <summary>One open WebSocket, after the handshake.</summary>
public interface IPushConnection : IAsyncDisposable
{
    /// <summary>The next text frame. Throws <see cref="PushTransportException"/> (<c>Closed</c>) when the socket closes.</summary>
    Task<string> ReceiveAsync(CancellationToken cancellationToken);

    Task SendAsync(string text, CancellationToken cancellationToken);

    /// <summary>Starts a close with <paramref name="code"/>; a pending receive then throws. Never throws.</summary>
    Task CloseAsync(int code);
}

/// <summary>Opens WebSockets. Injectable so tests run against an in-process relay.</summary>
public interface IPushTransport
{
    /// <summary>Throws <see cref="PushTransportException"/> when the handshake fails (<c>Rejected</c> or <c>Network</c>).</summary>
    Task<IPushConnection> ConnectAsync(Uri url, string bearer, CancellationToken cancellationToken);
}
