using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Sync;
using GNative.Desktop.Shell;
using HtmlText = GNative.Core.Mime.HtmlText;
using LoginCodeDetector = GNative.Core.Mime.LoginCodeDetector;

namespace GNative.Desktop.Services;

/// <summary>A notification that was posted and may still be on screen.</summary>
internal sealed record DeliveredNotification(AccountId Account, string ThreadId, string MessageId);

/// <summary>A sign-in code or link of new mail, for the HUD and the tray (the content never leaves the process).</summary>
public sealed record AccountSendUpdate(AccountId Account, SendUpdate Update);

public sealed partial class AppServices : INotificationResponder
{
    private readonly Dictionary<AccountId, AccountSyncStatus> _statuses = [];
    private readonly Dictionary<AccountId, (int Done, int Total)> _progress = [];

    /// <summary>When a download count last reached the UI: counts are published at most twice a second, the end always goes out.</summary>
    private readonly Dictionary<AccountId, DateTimeOffset> _progressPublishedAt = [];

    internal static readonly TimeSpan ProgressPublishInterval = TimeSpan.FromMilliseconds(500);
    private readonly Dictionary<AccountId, DateTimeOffset> _lastSync = [];

    /// <summary>When each account last showed it is working (a "syncing" status or a count); the footer ignores work older than the stale limit.</summary>
    private readonly Dictionary<AccountId, DateTimeOffset> _syncActivity = [];
    private readonly Dictionary<AccountId, CancellationTokenSource> _watchdogs = [];

    private readonly Dictionary<string, DeliveredNotification> _delivered = [];

    /// <summary>Codes and sign-in links of mail that arrives while the app runs, with the account that received them.</summary>
    public event Action<LoginCodeArrival>? LoginCodeArrived;

    /// <summary>The send queue's progress, for the composer's toast.</summary>
    public event Action<AccountSendUpdate>? SendUpdated;

    /// <summary>An action the user took was refused for good and reverted: the window says so.</summary>
    public event Action<AccountId, OperationKind, string>? ActionFailed;

    /// <summary>Sender images changed (lowercased addresses): redraw their avatars.</summary>
    public event Action<IReadOnlyList<string>>? AvatarsChanged;

    private void StartPump()
    {
        lock (_gate)
        {
            if (_pump is not null)
            {
                return;
            }

            _pumpStop = new CancellationTokenSource();
            var token = _pumpStop.Token;
            _pump = Task.Run(() => PumpAsync(token), CancellationToken.None);
        }
    }

    private async Task PumpAsync(CancellationToken token)
    {
        try
        {
            await foreach (var syncEvent in _coordinator.Events.ReadAllAsync(token).ConfigureAwait(false))
            {
                await HandleAsync(syncEvent).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The app is quitting.
        }
    }

    /// <summary>One sync event: bookkeeping per account, a data source update naming only that account, notifications and the badge.</summary>
    internal async Task HandleAsync(SyncEvent syncEvent)
    {
        var account = syncEvent.AccountId;
        if (Account(account) is null)
        {
            return;
        }

        switch (syncEvent.Kind)
        {
            case SyncEventKind.Status status:
                OnStatus(account, status.Value);
                Hub.Publish([account]);
                break;
            case SyncEventKind.Progress progress:
                var publish = false;
                lock (_gate)
                {
                    // A finished (or abandoned) download clears its count: the rest of the cycle shows plain "Syncing".
                    if (progress.Done < progress.Total)
                    {
                        _progress[account] = (progress.Done, progress.Total);
                    }
                    else
                    {
                        _ = _progress.Remove(account);
                    }

                    // The count itself moves with every batch, but the footer needs it twice a second at most; the end always goes out.
                    var now = _time.GetUtcNow();
                    publish = progress.Done >= progress.Total
                        || !_progressPublishedAt.TryGetValue(account, out var published)
                        || now - published >= ProgressPublishInterval;
                    if (publish)
                    {
                        _progressPublishedAt[account] = now;
                    }
                }

                if (progress.Done < progress.Total)
                {
                    NoteSyncActivity(account);
                }

                if (publish)
                {
                    Hub.Publish([account]);
                }

                break;
            case SyncEventKind.ThreadsChanged changed:
                await RetireNotificationsAsync(account, [.. changed.ThreadIds]).ConfigureAwait(false);
                await RefreshBadgeAsync().ConfigureAwait(false);
                Hub.Publish([account]);
                break;
            case SyncEventKind.NewMessages arrived:
                PublishCodes(arrived.Messages, account);
                await AnnounceAsync(arrived.Messages, account).ConfigureAwait(false);
                Hub.Publish([account]);
                break;
            case SyncEventKind.Send send:
                SendUpdated?.Invoke(new AccountSendUpdate(account, send.Update));
                Hub.Publish([account]);
                break;
            case SyncEventKind.ActionFailed failed:
                ActionFailed?.Invoke(account, failed.Kind, failed.Message);
                Hub.Publish([account]);
                break;
            case SyncEventKind.CountsChanged:
                await RefreshBadgeAsync().ConfigureAwait(false);
                Hub.Publish([account]);
                break;
            case SyncEventKind.LabelsChanged:
            case SyncEventKind.SnoozeWoke:
                Hub.Publish([account]);
                break;
            case SyncEventKind.AvatarsChanged avatars:
                AvatarsChanged?.Invoke([.. avatars.Addresses]);
                Hub.Publish([account]);
                break;
            default:
                break;
        }
    }

    private void OnStatus(AccountId account, AccountSyncStatus status)
    {
        var syncing = status is AccountSyncStatus.Syncing;
        lock (_gate)
        {
            _statuses[account] = status;
            if (!syncing && _watchdogs.Remove(account, out var watchdog))
            {
                watchdog.Cancel();
                watchdog.Dispose();
            }

            // "N of M" belongs to a download in flight: a status that is not "syncing" ends it, and a new cycle starts without a count.
            if (!syncing)
            {
                _ = _progress.Remove(account);
            }

            if (status is AccountSyncStatus.Idle { LastSync: { } last })
            {
                _lastSync[account] = last;
            }

            if (status is AccountSyncStatus.LoginExpired)
            {
                _ = _needsLogin.Add(account);
            }
            else
            {
                _ = _needsLogin.Remove(account);
            }
        }

        if (syncing)
        {
            NoteSyncActivity(account);
        }
    }

    // Notifications

    /// <summary>A notification per new message, unless the account's notifications are off. The payload always names the account.</summary>
    internal async Task AnnounceAsync(IReadOnlyList<NewMessage> messages, AccountId account)
    {
        if (!_configuration.FocusAllows(account) || !_preferences.NotificationsAllowed(account, _time.GetUtcNow()))
        {
            return;
        }

        foreach (var message in messages)
        {
            var id = $"{account.Value}|{message.MessageId}";
            var snippet = HtmlText.DecodeSnippet(message.Snippet);
            var code = LoginCodeDetector.Detect(message.Subject, message.BodyText.Length > 0 ? message.BodyText : snippet, sender: message.SenderEmail)?.Code;
            var title = message.SenderName ?? message.SenderEmail ?? "New message";
            var body = snippet.Length == 0 ? message.Subject : $"{message.Subject}\n{snippet}";
            var payload = new NotificationPayload(account, SystemLabel.Inbox, message.ThreadId);
            lock (_gate)
            {
                _delivered[id] = new DeliveredNotification(account, message.ThreadId, message.MessageId);
            }

            await _configuration.NotificationCenter.PostAsync(new MailNotification(id, title, body, payload, code is not null, _preferences.BannerAction)).ConfigureAwait(false);
        }
    }

    /// <summary>Takes down the notifications of messages that were read, archived or deleted somewhere else.</summary>
    internal async Task RetireNotificationsAsync(AccountId account, HashSet<string> threads)
    {
        List<KeyValuePair<string, DeliveredNotification>> candidates;
        lock (_gate)
        {
            candidates = [.. _delivered.Where(pair => pair.Value.Account == account && threads.Contains(pair.Value.ThreadId))];
        }

        var stale = new List<string>();
        foreach (var (id, entry) in candidates)
        {
            var message = await BestEffort(() => _store.GetMessageAsync(account, entry.MessageId)).ConfigureAwait(false);
            if (message is null || !message.IsUnread || !message.LabelIds.Contains(SystemLabel.Inbox))
            {
                stale.Add(id);
            }
        }

        if (stale.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            foreach (var id in stale)
            {
                _ = _delivered.Remove(id);
            }
        }

        await _configuration.NotificationCenter.RemoveAsync(stale).ConfigureAwait(false);
    }

    /// <summary>
    /// A click or an action button on a mail notification. Archive, Trash, Mark as Read and Copy Code act and return null; a plain click returns the
    /// intent to navigate to (that account, that thread), never a unified view.
    /// </summary>
    public async Task<NavigationIntent?> HandleAsync(string action, NotificationPayload payload)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(payload);
        if (Account(payload.Account) is null)
        {
            return null;
        }

        var thread = payload.ThreadId;
        switch (action)
        {
            case NotificationActions.Archive:
                _ = await BestEffort(() => Sync(payload.Account)?.ArchiveAsync([thread]) ?? Task.FromResult<MailOperation?>(null)).ConfigureAwait(false);
                return null;
            case NotificationActions.Trash:
                _ = await BestEffort(() => Sync(payload.Account)?.TrashAsync([thread]) ?? Task.FromResult<MailOperation?>(null)).ConfigureAwait(false);
                return null;
            case NotificationActions.MarkRead:
                // The whole thread, by account and thread id, through the same path as the list's "Mark as read"; it stays in the Inbox.
                _ = await BestEffort(() => Sync(payload.Account)?.MarkReadAsync([thread]) ?? Task.FromResult<MailOperation?>(null)).ConfigureAwait(false);
                return null;
            case NotificationActions.CopyCode:
                var messages = await BestEffort(() => _store.GetMessagesAsync(payload.Account, thread)).ConfigureAwait(false);
                if (messages is { Count: > 0 } && messages[^1] is { } last
                    && LoginCodeDetector.Detect(last.Subject, last.Snippet, sender: last.From?.Email)?.Code is { } code)
                {
                    _configuration.CopyText(code);

                    // Taking the code is an explicit read, whatever the "Mark as read" delay says.
                    _ = await BestEffort(() => Sync(payload.Account)?.MarkReadAsync([thread]) ?? Task.FromResult<MailOperation?>(null)).ConfigureAwait(false);
                }

                return null;
            default:
                var known = OrderedAccounts().Select(account => account.Id).ToHashSet();
                return NotificationRouter.Intent(payload, known);
        }
    }

    // Sign-in codes

    private void PublishCodes(IReadOnlyList<NewMessage> messages, AccountId account)
    {
        foreach (var message in messages)
        {
            if (LoginCodeDetector.Detect(message.Subject, message.BodyText.Length > 0 ? message.BodyText : message.Snippet, sender: message.SenderEmail) is not { } found)
            {
                continue;
            }

            LoginCodeKind kind;
            if (found.Code is { } code)
            {
                kind = new LoginCodeKind.Code(code);
            }
            else if (found.Link is { } link)
            {
                kind = new LoginCodeKind.Link(link);
            }
            else
            {
                continue;
            }

            LoginCodeArrived?.Invoke(new LoginCodeArrival(
                account,
                message.ThreadId,
                message.MessageId,
                message.SenderName ?? message.SenderEmail ?? "Sign-in",
                kind,
                message.ReceivedAt,
                message.SenderEmail));
        }
    }

    /// <summary>The equivalent of Swift's try?: a failure of a step that must never fail the caller is dropped; cancellation still unwinds.</summary>
    private static async Task<T?> BestEffort<T>(Func<Task<T>> step)
    {
        try
        {
            return await step().ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return default;
        }
    }
}
