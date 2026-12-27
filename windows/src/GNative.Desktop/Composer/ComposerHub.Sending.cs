using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Web;
using GNative.Desktop.Reader;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Composer;

public sealed partial class ComposerHub
{
    // MARK: Reader hand-offs

    /// <summary>
    /// "Draft with AI" in the reply box: the reply moves to the composer in the right pane with the AI bar open, where the writing
    /// shows. What was typed in the reply box comes along and the AI refines it.
    /// </summary>
    public void DraftReply(ConversationViewModel conversation)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        if (SourceFrom(conversation, null) is not { } source)
        {
            return;
        }

        var typed = conversation.ReplyText;
        Compose(conversation.ReplyAllSelected ? ComposerMode.ReplyAll : ComposerMode.Reply, source, typed);
        conversation.ReplyText = string.Empty;
        conversation.IsReplyFocused = false;
        if (_panel is { } panel)
        {
            panel.IsAiBarOpen = true;
        }
    }

    public static ReplySource? SourceFrom(ConversationViewModel conversation, string? messageId)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        if (conversation.Content is not { } content)
        {
            return null;
        }

        var message = (messageId is null ? null : content.Messages.FirstOrDefault(candidate => candidate.Id == messageId)) ?? content.Messages.LastOrNone();
        if (message is null)
        {
            return null;
        }

        static EmailAddress Address(ConversationParticipant participant) =>
            new(participant.Email, participant.Name.Length == 0 ? null : participant.Name);

        return new ReplySource(content.Key, message.Id, Address(message.Sender), content.Subject, message.Date)
        {
            To = [.. message.To.Select(Address)],
            Cc = [.. message.Cc.Select(Address)],
            PlainText = message.PlainText,
        };
    }

    /// <summary>A reply written in the reader's reply box goes out the same way as a message from the composer.</summary>
    public async Task<bool> SendQuickReplyAsync(string text, AccountId account, ConversationViewModel conversation, string? fromAddress = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(conversation);
        if (SourceFrom(conversation, null) is not { } source)
        {
            return false;
        }

        var sender = (fromAddress is null ? null : _senders.FirstOrDefault(candidate => candidate.AccountId == account && string.Equals(candidate.Email, fromAddress, StringComparison.OrdinalIgnoreCase)))
            ?? _senders.FirstOrDefault(candidate => candidate.AccountId == account && !candidate.IsAlias);
        var model = MakeModel(conversation.ReplyAllSelected ? ComposerMode.ReplyAll : ComposerMode.Reply, source, sender);
        // A reply starts from the address that received the message; an explicit choice in the From menu (another account, or an alias) wins.
        if (sender is not null && (fromAddress is not null || account != source.ThreadKey.Account))
        {
            model.From = sender;
        }

        return model.MakeOutgoing(Paragraphs(text), text) is { } draft && await StartAsync(draft, model).ConfigureAwait(true);
    }

    // MARK: Intents and sending

    public void Handle(ComposerIntent intent, ComposerModel model)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(model);
        IntentSink(intent);
        switch (intent)
        {
            case ComposerIntent.SaveDraft save:
                _ = SaveAsync(save.Draft, model);
                break;
            case ComposerIntent.Discard discard when _backend is { } backend:
                _ = DiscardInBackendAsync(backend, discard.DraftId, model.AccountId);
                break;
            default:
                break;
        }
    }

    /// <summary>Deletes the saved draft. A failure of the service (an account with no running sync, a store error) is shown, never thrown from a click handler.</summary>
    private async Task DiscardInBackendAsync(IComposerBackend backend, Guid draftId, AccountId account)
    {
        try
        {
            await backend.DiscardAsync(draftId, account).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Toasts.Show(new ComposerToast("Couldn’t discard the saved draft.", account, Duration: TimeSpan.FromSeconds(6), Kind: ComposerToastKind.Failure));
        }
    }

    private async Task SaveAsync(OutgoingDraft draft, ComposerModel model)
    {
        if (_backend is null)
        {
            // No engine yet (fixtures): saving always works.
            await Task.Delay(TimeSpan.FromMilliseconds(250)).ConfigureAwait(true);
            model.DraftSaved(_clock());
            return;
        }

        try
        {
            await _backend.SaveAsync(draft).ConfigureAwait(true);
            model.DraftSaved(_clock());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            model.DraftSaveFailed();
        }
    }

    /// <summary>Validates, serializes and starts the undo window. <paramref name="completion"/> runs when the composer should close.</summary>
    public async Task SendAsync(ComposerModel model, Action? completion = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model.Blocker is { } blocker)
        {
            Toasts.Show(new ComposerToast(Message(blocker), model.AccountId, Duration: TimeSpan.FromSeconds(4)));
            return;
        }

        var session = SessionFor(model);
        // Sending while the AI is still writing keeps what was there before it started.
        session.StopAi();
        model.IsSending = true;
        var html = await session.Editor.SerializeAsync(new SerializeOptions(null, SignatureAfterQuote: false)).ConfigureAwait(true);
        var text = await session.Editor.PlainTextAsync().ConfigureAwait(true);
        model.IsSending = false;
        if (model.MakeOutgoing(html, text) is not { } draft)
        {
            return;
        }

        Release(model);
        if (_panel?.Id == model.Id)
        {
            Panel = null;
        }

        completion?.Invoke();
        await StartAsync(draft, model).ConfigureAwait(true);
    }

    private async Task<bool> StartAsync(OutgoingDraft draft, ComposerModel model)
    {
        var account = draft.From.AccountId;
        if (_flow is null)
        {
            Toasts.Show(new ComposerToast("Couldn’t send the message.", account, Duration: TimeSpan.FromSeconds(8), Kind: ComposerToastKind.Failure));
            Reopen(model, draft);
            return false;
        }

        switch (await _flow.SendAsync(draft).ConfigureAwait(true))
        {
            case SendResult.Queued queued:
                _tickets[queued.Ticket.Id] = queued.Ticket;
                if (queued.Seconds > 0)
                {
                    Toasts.Show(
                        new ComposerToast($"Sending in {queued.Seconds} s", account, "Undo", TimeSpan.FromSeconds(queued.Seconds), ComposerToastKind.Sending),
                        () => _ = UndoAsync(queued.Ticket, model));
                }

                return true;
            case SendResult.Scheduled scheduled:
                _tickets[scheduled.Ticket.Id] = scheduled.Ticket;
                Toasts.Show(
                    new ComposerToast($"Scheduled for {DayText(scheduled.Date, Zone)}", account, "Undo", TimeSpan.FromSeconds(6), ComposerToastKind.Undoable),
                    () => _ = UndoAsync(scheduled.Ticket, model));
                return true;
            default:
                // Nothing was queued: the message comes back so the text is not lost.
                Reopen(model, draft);
                Toasts.Show(
                    new ComposerToast("Couldn’t send the message.", account, "Retry", TimeSpan.FromSeconds(8), ComposerToastKind.Failure),
                    () => _ = SendAsync(model));
                return false;
        }
    }

    /// <summary>The outbox reports how a queued message ended.</summary>
    public void SendUpdated(long sendId, SendPhase phase, AccountId account, Func<Task>? retry = null)
    {
        if (!_tickets.TryGetValue(sendId, out var ticket))
        {
            return;
        }

        switch (phase)
        {
            case SendPhase.Sent:
                _flow?.Settle(ticket);
                _tickets.Remove(sendId);
                Toasts.Show(new ComposerToast("Message sent", account, Duration: TimeSpan.FromSeconds(3), Kind: ComposerToastKind.Sent));
                break;
            case SendPhase.Waiting:
                Toasts.Show(new ComposerToast("Queued. It sends when you’re back online.", account, Duration: TimeSpan.FromSeconds(4)));
                break;
            case SendPhase.Failed:
                Toasts.Show(
                    new ComposerToast("Couldn’t send the message.", account, retry is null ? null : "Retry", TimeSpan.FromSeconds(8), ComposerToastKind.Failure),
                    retry is null ? null : () => _ = retry());
                break;
            case SendPhase.Cancelled:
                _tickets.Remove(sendId);
                break;
            default:
                break;
        }
    }

    /// <summary>Undo send: the queue gives the message back and the composer reopens with it (a scheduled message too).</summary>
    private async Task UndoAsync(SendTicket ticket, ComposerModel model)
    {
        if (_flow is null)
        {
            return;
        }

        if (await _flow.UndoAsync(ticket).ConfigureAwait(true) is not { } draft)
        {
            Toasts.Show(new ComposerToast("Too late to undo: the message is on its way.", ticket.AccountId, Duration: TimeSpan.FromSeconds(4)));
            return;
        }

        _tickets.Remove(ticket.Id);
        Reopen(model, draft);
    }

    public void Reopen(ComposerModel model, OutgoingDraft draft)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(draft);
        if (_panel is { } old)
        {
            Release(old);
        }

        model.Restore(draft);
        Panel = model;
    }

    public static string Message(SendBlocker blocker) => blocker switch
    {
        SendBlocker.NoRecipients => "Add a recipient before sending.",
        SendBlocker.InvalidAddress invalid => $"“{invalid.Address}” is not a valid address.",
        _ => "Already sending.",
    };

    public static string DayText(DateTimeOffset date, TimeZoneInfo zone) =>
        ZoneTime.Local(date, zone).ToString("ddd, MMM d 'at' HH:mm", System.Globalization.CultureInfo.InvariantCulture);
}
