using GNative.Core.Sync;
using GNative.Core.Imap;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Preferences;
using GNative.Desktop.Settings;

namespace GNative.Desktop.Services;

/// <summary>Labels: what the label sheets and Settings ask of an account (AppServices+Labels.swift, +Settings.swift).</summary>
public sealed partial class AppServices
{
    private AccountSync RequireSync(AccountId account) => Sync(account) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);

    /// <summary>The user labels of an account, A to Z (Settings).</summary>
    public async Task<IReadOnlyList<LabelItem>> SettingsLabelsAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        var labels = await _store.GetLabelsAsync(account, cancellationToken).ConfigureAwait(false);
        return
        [
            .. labels.Where(label => label.Kind == LabelKind.User)
                .Select(label => new LabelItem(label.Id, label.Name))
                .OrderBy(label => label.Name, StringComparer.CurrentCultureIgnoreCase),
        ];
    }

    /// <summary>"Retry Failed User Actions": a sync pass of every account sends what is waiting in the queue again.</summary>
    public void RetryFailedActions() => SyncAll();

    /// <summary>"Test Notifications": posts a local banner for the first account, with fictional text, to check the style.</summary>
    public async Task PostTestNotificationAsync()
    {
        if (OrderedAccounts() is not [{ } first, ..])
        {
            return;
        }

        await _configuration.NotificationCenter.PostAsync(new Shell.MailNotification(
            "gn.test." + Guid.NewGuid().ToString("N"),
            "Copera Mail",
            "This is a test notification.",
            new Shell.NotificationPayload(first.Id, SystemLabel.Inbox, "gn-test"), Primary: _preferences.BannerAction)).ConfigureAwait(false);
    }

    /// <summary>What each account takes on this computer (the Advanced panel's bar).</summary>
    public async Task<IReadOnlyList<CacheUsageItem>> CacheUsageAsync(CancellationToken cancellationToken = default) =>
        [.. (await _store.GetCacheUsageAsync(cancellationToken).ConfigureAwait(false)).Select(usage => new CacheUsageItem(usage.AccountId, usage.TotalBytes))];

    // Labels of a conversation (the sheets)

    /// <summary>
    /// Creates a user label (nested under <paramref name="parent"/> when given) on Gmail (IMAP CREATE) and in the sidebar; returns its id (its full
    /// name). Online only. Throws <see cref="LabelNameException"/> for a name refused before asking Gmail and <see cref="ImapException"/> when
    /// Gmail or the connection refuses; <see cref="LabelErrorMessage"/> words all of them.
    /// </summary>
    public async Task<string> CreateLabelAsync(string name, string? parent, AccountId account, CancellationToken cancellationToken = default)
    {
        var sync = RequireSync(account);
        var existing = (await _store.GetLabelsAsync(account, cancellationToken).ConfigureAwait(false)).Select(label => label.Name).ToList();
        var leaf = LabelNameRules.Validate(name, []);
        var full = LabelNameRules.FullName(leaf, parent);
        _ = LabelNameRules.Validate(full, existing);
        return await sync.CreateLabelAsync(full, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Renames a user label (IMAP RENAME); the labels nested under it follow, on Gmail and here, and so do the favourites.</summary>
    public async Task RenameLabelAsync(string id, string name, AccountId account, CancellationToken cancellationToken = default)
    {
        var sync = RequireSync(account);
        var labels = await _store.GetLabelsAsync(account, cancellationToken).ConfigureAwait(false);
        var current = labels.FirstOrDefault(label => label.Id == id && label.Kind == LabelKind.User) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
        var leaf = LabelNameRules.Validate(name, [], current.Name);
        var plan = LabelNameRules.RenamePlan([.. labels.Where(label => label.Kind == LabelKind.User).Select(label => (label.Id, label.Name))], id, leaf);
        var full = plan.FirstOrDefault(item => item.Id == id).Name;
        if (full is null || full == id)
        {
            return;
        }

        await sync.RenameLabelAsync(id, full, cancellationToken).ConfigureAwait(false);
        foreach (var item in plan)
        {
            if (_preferences.IsFavorite(item.Id, account))
            {
                _preferences.SetFavorite(false, item.Id, account);
                _preferences.SetFavorite(true, item.Name, account);
            }
        }
    }

    /// <summary>Deletes a user label from Gmail (IMAP DELETE). The conversations stay; they only lose the label.</summary>
    public async Task DeleteLabelAsync(string id, AccountId account, CancellationToken cancellationToken = default)
    {
        await RequireSync(account).DeleteLabelAsync(id, cancellationToken).ConfigureAwait(false);
        _preferences.SetFavorite(false, id, account);
    }

    /// <summary>The sentence the label sheets show for an error of create, rename or delete. It never carries the server's own words.</summary>
    public static string LabelErrorMessage(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error switch
        {
            LabelNameException name => name.Message,
            ImapException { Code: ImapFailureCode.AlreadyExists } => "A label with this name already exists.",
            ImapException { Code: ImapFailureCode.NonExistent } => "This label no longer exists on Gmail.",
            ImapException { Kind: ImapErrorKind.Connection or ImapErrorKind.Timeout } => "Can't reach Gmail. Check your connection and try again.",
            ImapException { Kind: ImapErrorKind.AuthenticationFailed } => "Gmail refused the login. Update the app password in Settings.",
            ImapException => "Gmail could not do this. Try again in a moment.",
            AppServicesException => "This account is not available.",
            _ => "Something went wrong. Try again.",
        };
    }
}
