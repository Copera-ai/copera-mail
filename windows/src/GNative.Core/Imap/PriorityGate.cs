namespace GNative.Core.Imap;

/// <summary>
/// Marks the IMAP calls made on behalf of the user (opening a conversation, an attachment, Show Original, a mailbox page): on a
/// <see cref="MailKitGmailServer"/> they are served ahead of the queued background work (backfill, prefetch, sweeps). The mark follows the
/// async flow of the caller, so it needs no parameter on every call. Everything else is background.
/// </summary>
public static class ImapPriority
{
    // The one ambient value of the engine. It is async-flow local (each caller sees only its own), never shared state between accounts.
    private static readonly AsyncLocal<bool> Current = new();

    /// <summary>Whether the calling flow is doing user-initiated work.</summary>
    public static bool IsForeground => Current.Value;

    /// <summary>Calls made until the scope is disposed are foreground.</summary>
    public static IDisposable Foreground()
    {
        var previous = Current.Value;
        Current.Value = true;
        return new Scope(previous);
    }

    private sealed class Scope(bool previous) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done)
            {
                return;
            }

            _done = true;
            Current.Value = previous;
        }
    }
}

/// <summary>
/// The single-connection gate of an account, with two lanes: foreground waiters are served before background ones, each lane in arrival
/// order. The operation that holds the gate is never interrupted; the next one is chosen when it releases.
/// </summary>
internal sealed class PriorityGate
{
    private readonly object _lock = new();
    private readonly LinkedList<TaskCompletionSource> _foreground = new();
    private readonly LinkedList<TaskCompletionSource> _background = new();
    private bool _held;

    /// <summary>Foreground callers queued right now (a long background loop looks at it between steps).</summary>
    public int ForegroundWaiting
    {
        get
        {
            lock (_lock)
            {
                return _foreground.Count;
            }
        }
    }

    public async Task WaitAsync(bool foreground, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LinkedListNode<TaskCompletionSource> node;
        var lane = foreground ? _foreground : _background;
        lock (_lock)
        {
            if (!_held)
            {
                _held = true;
                return;
            }

            node = lane.AddLast(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }

        using var registration = cancellationToken.Register(() =>
        {
            var removed = false;
            lock (_lock)
            {
                if (node.List is not null)
                {
                    lane.Remove(node);
                    removed = true;
                }
            }

            // Already handed the gate: the caller proceeds and its own work sees the cancelled token.
            if (removed)
            {
                _ = node.Value.TrySetCanceled(cancellationToken);
            }
        });
        await node.Value.Task.ConfigureAwait(false);
    }

    public void Release()
    {
        TaskCompletionSource? next = null;
        lock (_lock)
        {
            var lane = _foreground.Count > 0 ? _foreground : _background;
            if (lane.First is { } first)
            {
                next = first.Value;
                lane.RemoveFirst();
            }
            else
            {
                _held = false;
            }
        }

        _ = next?.TrySetResult();
    }
}
