using System.Globalization;
using System.Security;
using System.Text;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Preferences;
using GNative.Desktop.Settings;

namespace GNative.Desktop.Shell;

/// <summary>The data of a mail notification: account, mailbox and thread, nothing else (never an address, a subject or a body).</summary>
public sealed record NotificationPayload(AccountId Account, string Mailbox, string ThreadId)
{
    /// <summary>Where a plain click on the notification goes.</summary>
    public NavigationIntent Intent => new(Account, MailboxLabels.Selection(Mailbox, Account), ThreadId);
}

/// <summary>
/// Where a click (notification, link, URL) takes the main window. Always names the account: a notification of account B never becomes
/// "open the unified mailbox" or "open whatever account is selected".
/// </summary>
public sealed record NavigationIntent(AccountId Account, MailboxSelection Mailbox, string Thread)
{
    public ThreadKey Key => new(Account, Thread);
}

/// <summary>The action ids of the buttons on a mail notification.</summary>
public static class NotificationActions
{
    /// <summary>The click on the notification itself.</summary>
    public const string Default = "default";

    public const string Archive = "gn.notification.archive";
    public const string Trash = "gn.notification.trash";
    public const string MarkRead = "gn.notification.mark-read";
    public const string CopyCode = "gn.notification.copy-code";
}

/// <summary>A mail notification as the services hand it over.</summary>
public sealed record MailNotification(string Id, string Title, string Body, NotificationPayload Payload, bool HasCode = false, BannerAction Primary = BannerAction.Archive);

/// <summary>What the services need from the Windows notification centre; tests use a fake.</summary>
public interface INotificationCenter
{
    /// <summary>Registers for activations and asks nothing of the user (Windows needs no permission). False when notifications are unavailable.</summary>
    Task<bool> PrepareAsync();

    Task PostAsync(MailNotification notification);

    Task RemoveAsync(IReadOnlyList<string> ids);
}

public sealed class NoNotifications : INotificationCenter
{
    public Task<bool> PrepareAsync() => Task.FromResult(false);

    public Task PostAsync(MailNotification notification) => Task.CompletedTask;

    public Task RemoveAsync(IReadOnlyList<string> ids) => Task.CompletedTask;
}

/// <summary>Maps Gmail label ids to the sidebar selection and back (MailboxLabels in Notifications.swift).</summary>
public static class MailboxLabels
{
    public static string? LabelId(SystemMailbox mailbox) => mailbox switch
    {
        SystemMailbox.Inbox => SystemLabel.Inbox,
        SystemMailbox.Starred => SystemLabel.Starred,
        SystemMailbox.Sent => SystemLabel.Sent,
        SystemMailbox.Drafts => SystemLabel.Draft,
        SystemMailbox.Spam => SystemLabel.Spam,
        SystemMailbox.Trash => SystemLabel.Trash,
        _ => null,
    };

    public static MailboxSelection Selection(string labelId, AccountId account)
    {
        ArgumentNullException.ThrowIfNull(labelId);
        foreach (var mailbox in SystemMailboxInfo.All)
        {
            if (LabelId(mailbox) == labelId)
            {
                return MailboxSelection.System(mailbox);
            }
        }

        return MailboxSelection.Label(account, labelId);
    }
}

/// <summary>
/// The text a toast carries back when it is clicked: <c>gn=1&amp;action=...&amp;account=...&amp;mailbox=...&amp;thread=...</c>, every value
/// percent-encoded. Parsing refuses anything that is not complete.
/// </summary>
public static class NotificationArguments
{
    public static string Encode(NotificationPayload payload, string action)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(action);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"gn=1&action={Uri.EscapeDataString(action)}&account={Uri.EscapeDataString(payload.Account.Value)}&mailbox={Uri.EscapeDataString(payload.Mailbox)}&thread={Uri.EscapeDataString(payload.ThreadId)}");
    }

    /// <summary>The action and the payload, or null when the text is not one of ours or lacks an account or a thread.</summary>
    public static (string Action, NotificationPayload Payload)? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 4096)
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0)
            {
                values[pair[..equals]] = Uri.UnescapeDataString(pair[(equals + 1)..]);
            }
        }

        if (!values.TryGetValue("gn", out var marker) || marker != "1"
            || !values.TryGetValue("account", out var account) || account.Length == 0
            || !values.TryGetValue("mailbox", out var mailbox)
            || !values.TryGetValue("thread", out var thread) || thread.Length == 0)
        {
            return null;
        }

        return (values.GetValueOrDefault("action", NotificationActions.Default), new NotificationPayload(new AccountId(account), mailbox, thread));
    }
}

/// <summary>
/// The toast XML of a mail notification. The "Banner button" choice first (Archive, Trash or Mark as Read), then the other two of Archive and Trash, Copy Code when it carries a sign-in code; the account is the
/// toast's group, so two accounts never merge into one stack. All text is escaped (a subject can hold markup).
/// </summary>
public static class ToastXml
{
    public static string Build(MailNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        var xml = new StringBuilder();
        _ = xml.Append("<toast launch=\"").Append(Attribute(NotificationArguments.Encode(notification.Payload, NotificationActions.Default)))
            .Append("\" activationType=\"foreground\"><visual><binding template=\"ToastGeneric\"><text>")
            .Append(SecurityElement.Escape(notification.Title)).Append("</text><text>").Append(SecurityElement.Escape(notification.Body))
            .Append("</text></binding></visual><actions>");
        if (notification.HasCode)
        {
            AppendAction(xml, "Copy Code", notification.Payload, NotificationActions.CopyCode, critical: false);
        }

        AppendAction(xml, notification.Primary.ButtonTitle(), notification.Payload, ActionId(notification.Primary), critical: notification.Primary == BannerAction.Trash);
        foreach (var other in new[] { BannerAction.Archive, BannerAction.Trash })
        {
            if (other != notification.Primary)
            {
                AppendAction(xml, other.ButtonTitle(), notification.Payload, ActionId(other), critical: other == BannerAction.Trash);
            }
        }

        _ = xml.Append("</actions></toast>");
        return xml.ToString();
    }

    private static string ActionId(BannerAction action) => action switch
    {
        BannerAction.Archive => NotificationActions.Archive,
        BannerAction.MarkRead => NotificationActions.MarkRead,
        _ => NotificationActions.Trash,
    };

    private static void AppendAction(StringBuilder xml, string title, NotificationPayload payload, string action, bool critical)
    {
        _ = xml.Append("<action content=\"").Append(Attribute(title)).Append("\" arguments=\"")
            .Append(Attribute(NotificationArguments.Encode(payload, action))).Append("\" activationType=\"background\"");
        if (critical)
        {
            _ = xml.Append(" hint-buttonStyle=\"Critical\"");
        }

        _ = xml.Append("/>");
    }

    private static string Attribute(string value) => SecurityElement.Escape(value) ?? string.Empty;
}

/// <summary>Turns a notification payload into an intent (NotificationRouter in NavigationIntent.swift).</summary>
public static class NotificationRouter
{
    /// <summary>Null when the payload is missing or names an account the app does not have (it was removed).</summary>
    public static NavigationIntent? Intent(NotificationPayload? payload, IReadOnlySet<AccountId> knownAccounts)
    {
        ArgumentNullException.ThrowIfNull(knownAccounts);
        return payload is not null && knownAccounts.Contains(payload.Account) ? payload.Intent : null;
    }
}

/// <summary>What acts on a notification's buttons: the services (archive, trash, copy the code) or answers with where to navigate.</summary>
public interface INotificationResponder
{
    /// <summary>Archive, Trash and Copy Code act and return null; a plain click returns the intent for the window (null for an unknown account).</summary>
    Task<NavigationIntent?> HandleAsync(string action, NotificationPayload payload);
}

/// <summary>Receives the clicks on mail notifications (NotificationCoordinator.swift) and hands them to the services and the window.</summary>
public sealed class NotificationCoordinator(INotificationResponder responder, Func<NavigationIntent, Task> open)
{
    /// <summary>A toast was clicked; <paramref name="arguments"/> is what it carried. Text that is not ours is ignored.</summary>
    public async Task<bool> HandleAsync(string? arguments)
    {
        if (NotificationArguments.Parse(arguments) is not { } parsed)
        {
            return false;
        }

        if (await responder.HandleAsync(parsed.Action, parsed.Payload) is { } intent)
        {
            await open(intent);
        }

        return true;
    }
}
