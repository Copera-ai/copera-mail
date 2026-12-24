using System.Threading.Channels;

namespace GNative.Core.Push;

/// <summary>One WebSocket to the relay for one account, kept alive with backoff. Never touches the UI.</summary>
public sealed class PushClient : IAsyncDisposable
{
    /// <summary>The longest <see cref="StopAsync"/> waits for the loop to wind down.</summary>
    private static readonly TimeSpan StopDeadline = TimeSpan.FromSeconds(10);

    private readonly Channel<PushSignal> _signals = Channel.CreateUnbounded<PushSignal>(new UnboundedChannelOptions { SingleReader = true });
    private readonly string _accountHash;
    private readonly string _deviceId;
    private readonly PushConfig _config;
    private readonly IPushTransport _transport;
    private readonly PushTokenProvider _token;
    private readonly PushSleeper _sleeper;
    private readonly TimeProvider _time;
    private readonly ReconnectPolicy _policy;

    // Shared between the run loop, the watchdog and the control calls: touched under _gate, or volatile.
    private readonly object _gate = new();
    private Task? _runner;
    private CancellationTokenSource? _runCts;
    private CancellationTokenSource? _pauseCts;
    private IPushConnection? _connection;
    private bool _forceRefresh;
    private bool _forcedReconnect;
    private bool _stopRequested;
    private bool _finished;
    private volatile bool _sawReady;
    private volatile bool _sawPong;
    private volatile bool _updateRequired;

    public PushClient(
        string email,
        string deviceId,
        PushTokenProvider token,
        PushConfig? config = null,
        IPushTransport? transport = null,
        ReconnectPolicy? policy = null,
        PushSleeper? sleeper = null,
        TimeProvider? time = null)
    {
        _accountHash = PushAccount.Hash(email);
        _deviceId = deviceId;
        _token = token;
        _config = config ?? new PushConfig();
        _transport = transport ?? new ClientWebSocketTransport();
        _policy = policy ?? new ReconnectPolicy();
        _time = time ?? TimeProvider.System;
        _sleeper = sleeper ?? ((delay, cancellationToken) => Task.Delay(delay, _time, cancellationToken));
    }

    /// <summary>State changes, <c>ready</c> and history hints, in order. Completes after <see cref="StopAsync"/>.</summary>
    public ChannelReader<PushSignal> Signals => _signals.Reader;

    // MARK: Control

    public void Start()
    {
        lock (_gate)
        {
            if (_runner is not null || _finished)
            {
                return;
            }

            _stopRequested = false;
            _runCts = new CancellationTokenSource();
            var token = _runCts.Token;
            _runner = Task.Run(async () =>
            {
                try
                {
                    await RunAsync(token).ConfigureAwait(false);
                }
                finally
                {
                    RunEnded();
                }
            });
        }
    }

    /// <summary>The loop ended by itself (the relay refused for good): <see cref="Start"/> may run it again.</summary>
    private void RunEnded()
    {
        lock (_gate)
        {
            _runner = null;
            _runCts?.Dispose();
            _runCts = null;
        }
    }

    /// <summary>Closes the connection for good and completes <see cref="Signals"/>.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task? runner;
        IPushConnection? connection;
        lock (_gate)
        {
            _stopRequested = true;
            _finished = true;
            runner = _runner;
            connection = _connection;
            _runCts?.Cancel();
            _pauseCts?.Cancel();
        }

        if (connection is not null)
        {
            await connection.CloseAsync(1000).ConfigureAwait(false);
        }

        if (runner is not null)
        {
            try
            {
                await runner.WaitAsync(StopDeadline, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The loop is cancelled and winds down on its own; the signals still end now.
            }
        }

        Emit(new PushSignal.StateChanged(new PushState.Stopped(PushStopReason.Stopped)));
        _signals.Writer.TryComplete();
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    /// <summary>The network changed or the PC woke: drop the (possibly dead) connection and reconnect now, without backoff.</summary>
    public async Task ReconnectNowAsync()
    {
        IPushConnection? connection;
        lock (_gate)
        {
            if (_runner is null || _stopRequested)
            {
                return;
            }

            _forcedReconnect = true;
            connection = _connection;
            if (connection is null)
            {
                _pauseCts?.Cancel();
            }
        }

        if (connection is not null)
        {
            await connection.CloseAsync(1000).ConfigureAwait(false);
        }
    }

    // MARK: Loop

    private void Emit(PushSignal signal) => _signals.Writer.TryWrite(signal);

    private bool StopWanted(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return cancellationToken.IsCancellationRequested || _stopRequested;
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!StopWanted(cancellationToken))
        {
            Emit(new PushSignal.StateChanged(new PushState.Connecting()));
            var decision = await AttemptAsync(cancellationToken).ConfigureAwait(false);
            if (StopWanted(cancellationToken))
            {
                return;
            }

            if (decision is ReconnectDecision.GiveUp stop)
            {
                Emit(new PushSignal.StateChanged(new PushState.Stopped(stop.Reason)));
                return;
            }

            var reconnect = (ReconnectDecision.Reconnect)decision;
            bool skipWait;
            lock (_gate)
            {
                _forceRefresh = reconnect.FreshToken;
                skipWait = _forcedReconnect;
                _forcedReconnect = false;
            }

            if (!skipWait && reconnect.Delay > TimeSpan.Zero)
            {
                await WaitAsync(reconnect.Delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        Emit(new PushSignal.StateChanged(new PushState.WaitingToRetry(delay)));
        using var pause = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_gate)
        {
            _pauseCts = pause;
        }

        try
        {
            await _sleeper(delay, pause.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cut short by a forced reconnect or by stop: the loop checks which.
        }
        finally
        {
            lock (_gate)
            {
                _pauseCts = null;
            }
        }
    }

    private async Task<ReconnectDecision> AttemptAsync(CancellationToken cancellationToken)
    {
        bool forceRefresh;
        lock (_gate)
        {
            forceRefresh = _forceRefresh;
        }

        string bearer;
        try
        {
            bearer = await _token(forceRefresh, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Any token failure (offline refresh, revoked grant, cancel) is retried with backoff; the loop stops on cancel.
            return _policy.OnNetworkFailure();
        }

        var url = _config.Endpoint.Url(_accountHash, _deviceId);
        IPushConnection opened;
        try
        {
            opened = await _transport.ConnectAsync(url, bearer, cancellationToken).ConfigureAwait(false);
        }
        catch (PushTransportException error)
        {
            return Decide(error.Failure, TimeSpan.Zero);
        }
        catch (Exception)
        {
            // Not a transport failure (cancel, a broken injected transport): same as no answer.
            return _policy.OnNetworkFailure();
        }

        await using (opened.ConfigureAwait(false))
        {
            lock (_gate)
            {
                _connection = opened;
            }

            _sawReady = false;
            _sawPong = false;
            var started = _time.GetUtcNow();
            using var watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var watchdog = Task.Run(() => WatchAsync(opened, watchdogCts.Token), CancellationToken.None);
            var ending = await ReadAsync(opened, cancellationToken).ConfigureAwait(false);
            await watchdogCts.CancelAsync().ConfigureAwait(false);
            await watchdog.ConfigureAwait(false);
            lock (_gate)
            {
                _connection = null;
            }

            if (_updateRequired)
            {
                return new ReconnectDecision.GiveUp(PushStopReason.UpdateRequired);
            }

            return Decide(ending, _time.GetUtcNow() - started);
        }
    }

    private ReconnectDecision Decide(PushTransportFailure failure, TimeSpan uptime)
    {
        bool forced;
        lock (_gate)
        {
            forced = _forcedReconnect;
        }

        if (forced && failure is PushTransportFailure.Closed)
        {
            return new ReconnectDecision.Reconnect(TimeSpan.Zero, false);
        }

        return failure switch
        {
            PushTransportFailure.Rejected rejected => _policy.OnRejected(rejected.Status, rejected.RetryAfter),
            PushTransportFailure.Closed closed => _policy.OnClose(closed.Code, uptime),
            _ => _policy.OnNetworkFailure(),
        };
    }

    /// <summary>Reads frames until the connection ends; returns how.</summary>
    private async Task<PushTransportFailure> ReadAsync(IPushConnection connection, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                var text = await connection.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                if (!await HandleAsync(text, connection).ConfigureAwait(false))
                {
                    return new PushTransportFailure.Closed(1000);
                }
            }
            catch (PushTransportException error)
            {
                return error.Failure;
            }
            catch (OperationCanceledException)
            {
                return new PushTransportFailure.Closed(1000);
            }
            catch (Exception error)
            {
                return new PushTransportFailure.Network(error.Message);
            }
        }
    }

    /// <summary><c>false</c> ends the connection (an unsupported protocol version).</summary>
    private async Task<bool> HandleAsync(string text, IPushConnection connection)
    {
        switch (PushCodec.Decode(text))
        {
            case PushMessage.Ready ready:
                if (ready.ProtocolVersion > PushCodec.SupportedProtocol)
                {
                    _updateRequired = true;
                    await connection.CloseAsync(1000).ConfigureAwait(false);
                    return false;
                }

                _sawReady = true;
                lock (_gate)
                {
                    _policy.MarkReady();
                    _forceRefresh = false;
                }

                Emit(new PushSignal.StateChanged(new PushState.Connected()));
                Emit(new PushSignal.Ready());
                break;
            case PushMessage.Changed changed:
                Emit(new PushSignal.Changed(changed.HistoryId));
                break;
            case PushMessage.TestOk:
                _sawPong = true;
                break;
            default:
                // error, unknown types and undecodable frames are ignored.
                break;
        }

        return true;
    }

    /// <summary>Closes a connection that never says <c>ready</c> or stops answering <c>test</c>.</summary>
    private async Task WatchAsync(IPushConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await _sleeper(_config.ReadyTimeout, cancellationToken).ConfigureAwait(false);
            if (!_sawReady)
            {
                await connection.CloseAsync(1000).ConfigureAwait(false);
                return;
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                await _sleeper(_config.KeepaliveInterval, cancellationToken).ConfigureAwait(false);
                _sawPong = false;
                await connection.SendAsync(PushCodec.TestFrame, cancellationToken).ConfigureAwait(false);
                await _sleeper(_config.KeepaliveTimeout, cancellationToken).ConfigureAwait(false);
                if (!_sawPong)
                {
                    await connection.CloseAsync(1000).ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or PushTransportException)
        {
            // Cancelled with the connection, or the send failed because it already ended: the reader reports how.
        }
    }
}
