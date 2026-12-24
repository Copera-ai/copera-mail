namespace GNative.Core.Push;

public sealed record PushConfig
{
    public PushEndpoint Endpoint { get; init; } = new();

    /// <summary>How often a <c>test</c> frame checks that the connection is alive (the relay sends no pings).</summary>
    public TimeSpan KeepaliveInterval { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan KeepaliveTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long the relay has to send <c>ready</c> after the handshake.</summary>
    public TimeSpan ReadyTimeout { get; init; } = TimeSpan.FromSeconds(10);
}

public abstract record PushState
{
    private PushState()
    {
    }

    public sealed record Idle : PushState;

    public sealed record Connecting : PushState;

    /// <summary><c>ready</c> received.</summary>
    public sealed record Connected : PushState;

    public sealed record WaitingToRetry(TimeSpan After) : PushState;

    public sealed record Stopped(PushStopReason Reason) : PushState;
}

public abstract record PushSignal
{
    private PushSignal()
    {
    }

    public sealed record StateChanged(PushState State) : PushSignal;

    /// <summary>The relay accepted the connection: run a recovery sync (notices sent while offline are lost).</summary>
    public sealed record Ready : PushSignal;

    /// <summary>The mailbox changed up to this history id (a hint: sync from the stored id).</summary>
    public sealed record Changed(string HistoryId) : PushSignal;
}

/// <summary>Supplies the Google ID token the relay checks. <c>forceRefresh</c>: the last one was refused or expired.</summary>
public delegate Task<string> PushTokenProvider(bool forceRefresh, CancellationToken cancellationToken);

/// <summary>Waits <c>delay</c>; replaceable so tests run without real time.</summary>
public delegate Task PushSleeper(TimeSpan delay, CancellationToken cancellationToken);
