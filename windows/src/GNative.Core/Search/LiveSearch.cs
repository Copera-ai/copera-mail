using System.Threading.Channels;

namespace GNative.Core.Search;

public abstract record LiveSearchEvent
{
    private LiveSearchEvent()
    {
    }

    /// <summary>The search box was cleared: drop the results.</summary>
    public sealed record Cleared : LiveSearchEvent;

    /// <summary>The local answer (the server has not answered yet).</summary>
    public sealed record Local(string Text, SearchOutcome Outcome) : LiveSearchEvent;

    /// <summary>The final, merged answer.</summary>
    public sealed record Finished(string Text, SearchOutcome Outcome) : LiveSearchEvent;

    public sealed record Failed(string Text, string Message) : LiveSearchEvent;
}

/// <summary>
/// Search as you type: waits <c>debounce</c> after the last keystroke, cancels the previous search (and its server calls) when a new
/// one arrives, and never delivers an answer for a query that is no longer current.
/// </summary>
public sealed class LiveSearch : IDisposable
{
    private readonly Channel<LiveSearchEvent> _events = Channel.CreateUnbounded<LiveSearchEvent>(
        new UnboundedChannelOptions { SingleReader = true });

    private readonly SearchService _service;
    private readonly TimeSpan _debounce;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly object _gate = new();
    private int _generation;
    private CancellationTokenSource? _current;

    public LiveSearch(SearchService service, TimeSpan? debounce = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        _debounce = debounce ?? TimeSpan.FromMilliseconds(200);
        _delay = delay ?? Task.Delay;
    }

    /// <summary>The answers, in order. Read it from one place.</summary>
    public IAsyncEnumerable<LiveSearchEvent> ReadEventsAsync(CancellationToken cancellationToken = default) =>
        _events.Reader.ReadAllAsync(cancellationToken);

    /// <summary>Call on every change of the search text or scope.</summary>
    public void Submit(string text, SearchScope scope, int limit = 100)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(scope);
        int generation;
        CancellationTokenSource source;
        lock (_gate)
        {
            generation = ++_generation;
            _current?.Cancel();
            if (text.Trim().Length == 0)
            {
                _current = null;
                _events.Writer.TryWrite(new LiveSearchEvent.Cleared());
                return;
            }

            source = new CancellationTokenSource();
            _current = source;
        }

        _ = Task.Run(() => RunAsync(text, scope, limit, generation, source));
    }

    /// <summary>Stops the search in flight, if any, without clearing the results.</summary>
    public void Cancel()
    {
        lock (_gate)
        {
            _generation++;
            _current?.Cancel();
            _current = null;
        }
    }

    public void Dispose()
    {
        Cancel();
        _events.Writer.TryComplete();
    }

    private async Task RunAsync(string text, SearchScope scope, int limit, int generation, CancellationTokenSource source)
    {
        try
        {
            var token = source.Token;
            await _delay(_debounce, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var outcome = await _service.SearchAsync(
                text,
                scope,
                limit,
                partial =>
                {
                    Deliver(new LiveSearchEvent.Local(text, partial), generation);
                    return Task.CompletedTask;
                },
                token).ConfigureAwait(false);
            Deliver(new LiveSearchEvent.Finished(text, outcome), generation);
        }
        catch (OperationCanceledException)
        {
            // Superseded or cancelled: nothing to deliver.
        }
#pragma warning disable CA1031 // Any failure of the search becomes a Failed event; the loop must not crash the process.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Deliver(new LiveSearchEvent.Failed(text, exception.Message), generation);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_current, source))
                {
                    _current = null;
                }
            }

            source.Dispose();
        }
    }

    private void Deliver(LiveSearchEvent item, int generation)
    {
        lock (_gate)
        {
            if (generation == _generation)
            {
                _events.Writer.TryWrite(item);
            }
        }
    }
}
