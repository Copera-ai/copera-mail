using GNative.Core.Mail;
using GNative.Core.Web;

namespace GNative.Desktop.Composer;

/// <summary>A message in the send queue.</summary>
public readonly record struct SendTicket(long Id, AccountId AccountId, DateTimeOffset? ScheduledAt = null);

/// <summary>What the composer needs from the domain (the app implements it over the engine; tests use a fake).</summary>
public interface IComposerBackend
{
    /// <summary>Queues the message: it leaves after <paramref name="undoDelay"/>, or at the draft's schedule. Offline it waits in the queue.</summary>
    Task<SendTicket> SendAsync(OutgoingDraft draft, TimeSpan undoDelay, CancellationToken cancellationToken = default);

    /// <summary>Takes the message back. False when the undo window is over.</summary>
    Task<bool> CancelAsync(SendTicket ticket, CancellationToken cancellationToken = default);

    Task SaveAsync(OutgoingDraft draft, CancellationToken cancellationToken = default);

    Task DiscardAsync(Guid draftId, AccountId account, CancellationToken cancellationToken = default);
}

/// <summary>How a send ended.</summary>
public abstract record SendResult
{
    private SendResult()
    {
    }

    /// <summary>In the undo window of <paramref name="Seconds"/>.</summary>
    public sealed record Queued(SendTicket Ticket, int Seconds) : SendResult;

    public sealed record Scheduled(SendTicket Ticket, DateTimeOffset Date) : SendResult;

    public sealed record Failed(string Message) : SendResult;
}

/// <summary>Send and undo send, without any view: the queue is the domain's, this keeps what is needed to reopen the draft.</summary>
public sealed class ComposerSendFlow
{
    private readonly IComposerBackend _backend;
    private readonly Func<TimeSpan> _undoDelay;
    private readonly Dictionary<SendTicket, OutgoingDraft> _drafts = [];

    public ComposerSendFlow(IComposerBackend backend, Func<TimeSpan> undoDelay)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(undoDelay);
        _backend = backend;
        _undoDelay = undoDelay;
    }

    public async Task<SendResult> SendAsync(OutgoingDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var delay = draft.ScheduledAt is null ? _undoDelay() : TimeSpan.Zero;
        try
        {
            var ticket = await _backend.SendAsync(draft, delay, cancellationToken).ConfigureAwait(true);
            _drafts[ticket] = draft;
            return draft.ScheduledAt is { } date
                ? new SendResult.Scheduled(ticket, date)
                : new SendResult.Queued(ticket, (int)Math.Round(delay.TotalSeconds, MidpointRounding.AwayFromZero));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new SendResult.Failed("Couldn’t send the message.");
        }
    }

    /// <summary>Undo send. Returns the message to reopen in the composer, or null when it was too late (it is already on its way).</summary>
    public async Task<OutgoingDraft?> UndoAsync(SendTicket ticket, CancellationToken cancellationToken = default)
    {
        if (!_drafts.TryGetValue(ticket, out var draft))
        {
            return null;
        }

        bool cancelled;
        try
        {
            cancelled = await _backend.CancelAsync(ticket, cancellationToken).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }

        if (!cancelled)
        {
            return null;
        }

        _drafts.Remove(ticket);
        return draft;
    }

    /// <summary>The window is over; the ticket is no longer needed.</summary>
    public void Settle(SendTicket ticket) => _drafts.Remove(ticket);
}
