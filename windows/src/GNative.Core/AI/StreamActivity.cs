using System.Runtime.CompilerServices;

namespace GNative.Core.AI;

/// <summary>
/// The deadlines of one streamed call: an idle one (nothing arrived for a while; every <see cref="Touch"/> restarts it) and an
/// optional total one, linked to the caller's token. When either fires, <see cref="Token"/> is cancelled and
/// <see cref="TimedOut"/> is true.
/// </summary>
internal sealed class StreamActivity : IDisposable
{
    private readonly CancellationTokenSource _idle = new();
    private readonly CancellationTokenSource? _total;
    private readonly CancellationTokenSource _linked;
    private readonly TimeSpan _idleTimeout;

    public StreamActivity(TimeSpan idle, TimeSpan? total, CancellationToken external)
    {
        _idleTimeout = idle < TimeSpan.Zero && idle != Timeout.InfiniteTimeSpan ? TimeSpan.Zero : idle;
        _total = total is { } limit ? new CancellationTokenSource(limit < TimeSpan.Zero ? TimeSpan.Zero : limit) : null;
        _linked = _total is null
            ? CancellationTokenSource.CreateLinkedTokenSource(external, _idle.Token)
            : CancellationTokenSource.CreateLinkedTokenSource(external, _idle.Token, _total.Token);
        Touch();
    }

    /// <summary>Cancelled by the caller, the idle deadline or the total deadline.</summary>
    public CancellationToken Token => _linked.Token;

    /// <summary>True when a deadline (not the caller) cancelled <see cref="Token"/>.</summary>
    public bool TimedOut => _idle.IsCancellationRequested || (_total?.IsCancellationRequested ?? false);

    /// <summary>A sign of life: the idle deadline starts again.</summary>
    public void Touch()
    {
        try
        {
            _idle.CancelAfter(_idleTimeout);
        }
        catch (ObjectDisposedException)
        {
            // The call is over; nothing to restart.
        }
    }

    /// <summary>The caller has the floor (a chunk was handed over): its time is not the provider's silence.</summary>
    public void Pause()
    {
        try
        {
            _idle.CancelAfter(Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // The call is over; nothing to pause.
        }
    }

    public void Dispose()
    {
        _linked.Dispose();
        _total?.Dispose();
        _idle.Dispose();
    }
}

/// <summary>The common shell of every streamed call: deadlines, cancellation and the mapping of any failure to <see cref="AIException"/>.</summary>
internal static class StreamGuard
{
    /// <summary>
    /// Runs <paramref name="work"/> under the deadlines. Its raw exceptions (HTTP, I/O, cancellation by a deadline) become
    /// <see cref="AIException"/>; cancellation by the caller stays an <see cref="OperationCanceledException"/>. Leaving the
    /// <c>await foreach</c> early disposes <paramref name="work"/>'s iterator, which closes the connection or kills the child.
    /// </summary>
    public static async IAsyncEnumerable<AIChunk> Run(
        TimeSpan idle,
        TimeSpan? total,
        Func<StreamActivity, CancellationToken, IAsyncEnumerable<AIChunk>> work,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var activity = new StreamActivity(idle, total, cancellationToken);
        await using var inner = work(activity, activity.Token).GetAsyncEnumerator(activity.Token);
        while (true)
        {
            bool has;
            try
            {
                activity.Touch();
                has = await inner.MoveNextAsync();
            }
#pragma warning disable CA1031 // Every failure of a stream is reported as an AIError (the Swift mapError does the same); the cause is mapped, never lost.
            catch (Exception error)
#pragma warning restore CA1031
            {
                throw AIHttp.MapException(error, activity.TimedOut, cancellationToken);
            }

            if (!has)
            {
                yield break;
            }

            activity.Pause();
            yield return inner.Current;
        }
    }
}
