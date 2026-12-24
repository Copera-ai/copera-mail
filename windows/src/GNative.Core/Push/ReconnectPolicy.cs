namespace GNative.Core.Push;

/// <summary>Why a push client ended for good.</summary>
public readonly record struct PushStopReason(PushStopKind Kind, int Status = 0)
{
    /// <summary>Close 4001: another instance owns this device id. Reconnecting would start a fight.</summary>
    public static PushStopReason Replaced { get; } = new(PushStopKind.Replaced);

    /// <summary>The relay speaks a newer protocol than this build.</summary>
    public static PushStopReason UpdateRequired { get; } = new(PushStopKind.UpdateRequired);

    /// <summary><c>StopAsync</c> was called.</summary>
    public static PushStopReason Stopped { get; } = new(PushStopKind.Stopped);

    /// <summary>The relay refused the request for a reason retrying cannot fix (400, 403, 426).</summary>
    public static PushStopReason Rejected(int status) => new(PushStopKind.Rejected, status);
}

public enum PushStopKind
{
    Replaced,
    UpdateRequired,
    Rejected,
    Stopped,
}

/// <summary>What the client does after a connection ended.</summary>
public abstract record ReconnectDecision
{
    private ReconnectDecision()
    {
    }

    public sealed record GiveUp(PushStopReason Reason) : ReconnectDecision;

    /// <summary>Reconnect after <paramref name="Delay"/>. <paramref name="FreshToken"/>: ask for a new ID token first (4401, 401).</summary>
    public sealed record Reconnect(TimeSpan Delay, bool FreshToken) : ReconnectDecision;
}

/// <summary>Backoff with jitter and the relay's close codes (protocol doc, reconnection section). Used by one run loop only.</summary>
public sealed class ReconnectPolicy
{
    private int _failures;
    private int _quickReauths;
    private bool _retriedAuth;

    public TimeSpan Base { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan Maximum { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Cap for a <c>Retry-After</c> hint.</summary>
    public TimeSpan RetryAfterCap { get; init; } = TimeSpan.FromSeconds(600);

    /// <summary>A connection that lived this long counts as healthy and resets the backoff.</summary>
    public TimeSpan StableUptime { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How many 4401 in a row reconnect at once, before they are treated as a failure.</summary>
    public int MaxQuickReauth { get; init; } = 2;

    /// <summary>A factor in <c>0...1</c> applied to the computed delay. Tests pin it to 1.</summary>
    public Func<double> Jitter { get; init; } = static () => 0.5 + (System.Random.Shared.NextDouble() * 0.5);

    /// <summary><c>ready</c> arrived: the next failure starts again at the base delay.</summary>
    public void MarkReady()
    {
        _failures = 0;
        _quickReauths = 0;
        _retriedAuth = false;
    }

    private TimeSpan NextBackoff()
    {
        var ceiling = Math.Min(Maximum.TotalSeconds, Base.TotalSeconds * Math.Pow(2, _failures));
        _failures++;
        return TimeSpan.FromSeconds(ceiling * Math.Clamp(Jitter(), 0, 1));
    }

    /// <summary>The socket closed after <paramref name="uptime"/> of being open.</summary>
    public ReconnectDecision OnClose(int? code, TimeSpan uptime)
    {
        if (uptime >= StableUptime)
        {
            _failures = 0;
        }

        switch (code)
        {
            case 4001:
                return new ReconnectDecision.GiveUp(PushStopReason.Replaced);
            case 4401:
                if (_quickReauths < MaxQuickReauth)
                {
                    _quickReauths++;
                    return new ReconnectDecision.Reconnect(TimeSpan.Zero, true);
                }

                return new ReconnectDecision.Reconnect(NextBackoff(), true);
            default:
                // 1000, 1006, 1011, 4008 and anything unknown: a dropped connection.
                return new ReconnectDecision.Reconnect(NextBackoff(), false);
        }
    }

    /// <summary>The handshake was refused with an HTTP status.</summary>
    public ReconnectDecision OnRejected(int status, TimeSpan? retryAfter)
    {
        switch (status)
        {
            case 401:
                if (!_retriedAuth)
                {
                    _retriedAuth = true;
                    return new ReconnectDecision.Reconnect(TimeSpan.Zero, true);
                }

                return new ReconnectDecision.Reconnect(NextBackoff(), true);
            case 429 or 503:
                var hint = TimeSpan.FromSeconds(Math.Min(Math.Max(retryAfter?.TotalSeconds ?? 0, 0), RetryAfterCap.TotalSeconds));
                var backoff = NextBackoff();
                return new ReconnectDecision.Reconnect(backoff > hint ? backoff : hint, false);
            case 400 or 403 or 426:
                return new ReconnectDecision.GiveUp(PushStopReason.Rejected(status));
            default:
                return new ReconnectDecision.Reconnect(NextBackoff(), false);
        }
    }

    /// <summary>No answer at all (offline, DNS, TLS) or no token.</summary>
    public ReconnectDecision OnNetworkFailure() => new ReconnectDecision.Reconnect(NextBackoff(), false);
}
