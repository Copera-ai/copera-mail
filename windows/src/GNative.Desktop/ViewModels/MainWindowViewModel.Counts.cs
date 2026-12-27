using System.Globalization;
using GNative.Core.Mail;
using GNative.Desktop.Mail;
using GNative.Desktop.Services;

namespace GNative.Desktop.ViewModels;

/// <summary>The numbers the window shows from the server (IMAP STATUS), as the list header's subtitle (MainWindowModel+Counts.swift).</summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// "12,480 messages · 1,284 unread" from the server's exact totals; without them (the server has not answered yet, or the mailbox is
    /// virtual) the unread threads loaded so far.
    /// </summary>
    public static string ListSubtitleOf((int Messages, int Unread)? sizes, int loadedUnread, CultureInfo? culture = null)
    {
        if (sizes is { } known)
        {
            var messages = known.Messages == 1 ? "1 message" : $"{Counts.Grouped(known.Messages, culture)} messages";
            return known.Unread > 0 ? $"{messages} · {Counts.Grouped(known.Unread, culture)} unread" : messages;
        }

        return loadedUnread > 0 ? $"{loadedUnread} unread" : string.Empty;
    }

    /// <summary>
    /// The server's exact message and unread totals of the mailbox or label on screen, summed over the accounts of the scope. <c>null</c>
    /// until the server has answered for every account in scope, and for the virtual mailboxes (Starred, Snoozed).
    /// </summary>
    private (int Messages, int Unread)? ServerSizes()
    {
        var scope = Navigation.Scope;
        switch (Navigation.Mailbox)
        {
            case MailboxSelection.SystemBox box:
                var included = _accountList.Where(account => scope.Includes(account.Id)).Select(account => account.Id).ToHashSet();
                if (_source.Mailboxes().FirstOrDefault(item => item.Mailbox == box.Mailbox) is not { } item)
                {
                    return null;
                }

                var stats = item.Stats.Where(stat => included.Contains(stat.Account)).ToList();
                return stats.Count == 0 || stats.Count != included.Count ? null : (stats.Sum(stat => stat.Messages), stats.Sum(stat => stat.Unread));
            case MailboxSelection.LabelBox label:
                return _source.Labels(label.Account).FirstOrDefault(candidate => candidate.Id == label.LabelId) is { Messages: { } messages } found
                    ? (messages, found.Unread)
                    : null;
            default:
                return null;
        }
    }

    /// <summary>Shows a sync status in the sidebar footer without a live source (the fixture screenshots of the download progress).</summary>
    public void PreviewSyncStatus(SyncStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        FooterDotKind = status.Kind == SyncStatusKind.Synced ? FooterDot.Ok : FooterDot.Busy;
        SyncText = FooterTextOf(status, _source.Now, _zone);
    }
}
