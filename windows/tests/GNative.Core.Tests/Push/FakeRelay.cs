using System.Threading.Channels;
using GNative.Core.Push;

namespace GNative.Core.Tests.Push;

/// <summary>An in-process relay: a script of what each connection attempt gets. Ports <c>FakeRelay.swift</c>.</summary>
public abstract record RelayPlan
{
    private RelayPlan()
    {
    }

    public sealed record Reject(int Status, double? RetryAfter) : RelayPlan;

    public sealed record Offline : RelayPlan;

    public sealed record Accept(string[] Frames, bool AutoPong = false) : RelayPlan;
}

public sealed class FakeConnection : IPushConnection
{
    private readonly Channel<string> _feed = Channel.CreateUnbounded<string>();
    private readonly bool _autoPong;
    private readonly List<string> _sent = [];
    private int _closedWith = -1;

    public FakeConnection(string[] frames, bool autoPong)
    {
        _autoPong = autoPong;
        foreach (var frame in frames)
        {
            _feed.Writer.TryWrite(frame);
        }
    }

    public IReadOnlyList<string> Sent
    {
        get
        {
            lock (_sent)
            {
                return [.. _sent];
            }
        }
    }

    public int? ClosedWith => Volatile.Read(ref _closedWith) is var code and not -1 ? code : null;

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

    public Task SendAsync(string text, CancellationToken cancellationToken)
    {
        lock (_sent)
        {
            _sent.Add(text);
        }

        if (_autoPong)
        {
            _feed.Writer.TryWrite(Frames.TestOk);
        }

        return Task.CompletedTask;
    }

    public Task CloseAsync(int code)
    {
        Volatile.Write(ref _closedWith, code);
        Drop(code);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed record Attempt(Uri Url, string Bearer);

public sealed class FakeRelay(params RelayPlan[] plans) : IPushTransport
{
    private readonly Queue<RelayPlan> _plans = new(plans);
    private readonly List<Attempt> _attempts = [];
    private readonly List<FakeConnection> _connections = [];

    public IReadOnlyList<Attempt> Attempts
    {
        get
        {
            lock (_attempts)
            {
                return [.. _attempts];
            }
        }
    }

    public IReadOnlyList<FakeConnection> Connections
    {
        get
        {
            lock (_connections)
            {
                return [.. _connections];
            }
        }
    }

    public Task<IPushConnection> ConnectAsync(Uri url, string bearer, CancellationToken cancellationToken)
    {
        RelayPlan plan;
        lock (_attempts)
        {
            _attempts.Add(new Attempt(url, bearer));
            // Once the plans run out a connection stays silent and open.
            plan = _plans.Count == 0 ? new RelayPlan.Accept([]) : _plans.Dequeue();
        }

        switch (plan)
        {
            case RelayPlan.Reject reject:
                throw new PushTransportException(new PushTransportFailure.Rejected(
                    reject.Status, reject.RetryAfter is { } seconds ? TimeSpan.FromSeconds(seconds) : null));
            case RelayPlan.Offline:
                throw new PushTransportException(new PushTransportFailure.Network("offline"));
            case RelayPlan.Accept accept:
                var connection = new FakeConnection(accept.Frames, accept.AutoPong);
                lock (_connections)
                {
                    _connections.Add(connection);
                }

                return Task.FromResult<IPushConnection>(connection);
            default:
                throw new InvalidOperationException("unknown plan");
        }
    }
}

public static class Frames
{
    public const string Ready = "{\"type\":\"ready\",\"protocol\":1}";
    public const string TestOk = "{\"type\":\"test.ok\"}";

    public static string Changed(string id) => "{\"type\":\"gmail.changed\",\"historyId\":\"" + id + "\"}";
}

/// <summary>Records every signal the client emits.</summary>
public sealed class SignalLog
{
    private readonly List<PushSignal> _signals = [];

    private readonly Task _pump;

    public SignalLog(PushClient client)
    {
        _pump = Task.Run(async () =>
        {
            await foreach (var signal in client.Signals.ReadAllAsync())
            {
                lock (_signals)
                {
                    _signals.Add(signal);
                }
            }
        });
    }

    /// <summary>Completes once the client's signal stream ended and every signal was recorded.</summary>
    public Task Drained => _pump.WaitAsync(TimeSpan.FromSeconds(10));

    public IReadOnlyList<PushSignal> Signals
    {
        get
        {
            lock (_signals)
            {
                return [.. _signals];
            }
        }
    }

    public async Task<bool> WaitAsync(Func<IReadOnlyList<PushSignal>, bool> predicate, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTime.UtcNow < deadline)
        {
            if (predicate(Signals))
            {
                return true;
            }

            await Task.Delay(5);
        }

        return predicate(Signals);
    }

    public int ReadyCount => Signals.Count(s => s is PushSignal.Ready);

    public string[] Changes => [.. Signals.OfType<PushSignal.Changed>().Select(c => c.HistoryId)];

    public PushStopReason? StopReason => Signals
        .Select(s => s is PushSignal.StateChanged { State: PushState.Stopped stopped } ? (PushStopReason?)stopped.Reason : null)
        .FirstOrDefault(r => r is not null);

    public double[] Waits => [.. Signals
        .Select(s => s is PushSignal.StateChanged { State: PushState.WaitingToRetry wait } ? wait.After.TotalSeconds : (double?)null)
        .Where(d => d is not null).Select(d => d!.Value)];

    public bool HasState(PushState state) => Signals.Any(s => s is PushSignal.StateChanged changed && changed.State == state);
}

/// <summary>Records the delays the client asks for and returns at once; delays of 1000 s or more never return (long timers).</summary>
public sealed class TestSleeper(params double[] realPauses)
{
    private readonly List<double> _delays = [];

    public double[] Delays
    {
        get
        {
            lock (_delays)
            {
                return [.. _delays];
            }
        }
    }

    /// <summary><c>realPauses</c>: delays that really sleep 20 ms (to give the other side time to answer).</summary>
    public PushSleeper Sleep => async (delay, cancellationToken) =>
    {
        lock (_delays)
        {
            _delays.Add(delay.TotalSeconds);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (delay.TotalSeconds >= 1_000)
        {
            await Task.Delay(TimeSpan.FromHours(1), cancellationToken);
        }

        if (realPauses.Contains(delay.TotalSeconds))
        {
            await Task.Delay(20, cancellationToken);
        }
        else
        {
            await Task.Yield();
        }
    };
}

public sealed class TokenLog
{
    private readonly List<bool> _calls = [];

    public bool[] Calls
    {
        get
        {
            lock (_calls)
            {
                return [.. _calls];
            }
        }
    }

    public PushTokenProvider Provider => (force, _) =>
    {
        lock (_calls)
        {
            _calls.Add(force);
        }

        return Task.FromResult("test-id-token");
    };
}
