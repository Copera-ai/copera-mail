using GNative.Core.Gmail;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Preferences;
using GNative.Desktop.Settings;

namespace GNative.Desktop.Services;

/// <summary>Labels and filters: what the label sheets and Settings ask of an account (AppServices+Labels.swift, +Settings.swift).</summary>
public sealed partial class AppServices
{
    private GmailClient RequireClient(AccountId account) => ClientOf(account) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);

    /// <summary>The user labels of an account, A to Z (Settings and the filter editor).</summary>
    public async Task<IReadOnlyList<LabelItem>> SettingsLabelsAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        var labels = await RequireClient(account).ListLabelsAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. labels.Where(label => label.Type == "user" && label.Id is not null)
                .Select(label => new LabelItem(label.Id!, label.Name))
                .OrderBy(label => label.Name, StringComparer.CurrentCultureIgnoreCase),
        ];
    }

    public async Task<IReadOnlyList<FilterItem>> FiltersAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        var client = RequireClient(account);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var label in await SettingsLabelsAsync(account, cancellationToken).ConfigureAwait(false))
        {
            _ = names.TryAdd(label.Id, label.Name);
        }

        var filters = await client.ListFiltersAsync(cancellationToken).ConfigureAwait(false);
        return [.. filters.Where(filter => filter.Id is not null).Select(filter => new FilterItem(filter.Id!, FilterMapping.Draft(filter, names)))];
    }

    /// <summary>
    /// Gmail has no filter update: the new filter is created first and the old one deleted after, so a failure never leaves the account
    /// without the filter.
    /// </summary>
    public async Task<FilterItem> SaveFilterAsync(FilterDraft draft, string? replacing, AccountId account, CancellationToken cancellationToken = default)
    {
        var client = RequireClient(account);
        var created = await client.CreateFilterAsync(FilterMapping.Gmail(draft), cancellationToken).ConfigureAwait(false);
        var newId = created.Id ?? throw new AppServicesException("Gmail returned a filter without an id");
        if (replacing is not null)
        {
            await client.DeleteFilterAsync(replacing, cancellationToken).ConfigureAwait(false);
        }

        return new FilterItem(newId, draft);
    }

    public Task DeleteFilterAsync(string id, AccountId account, CancellationToken cancellationToken = default) =>
        RequireClient(account).DeleteFilterAsync(id, cancellationToken);

    /// <summary>"Retry Failed User Actions": a sync pass of every account sends what is waiting in the queue again.</summary>
    public void RetryFailedActions() => SyncAll();

    /// <summary>"Test Push Notifications": posts a local banner for the first account, with fictional text, to check the style.</summary>
    public async Task PostTestNotificationAsync()
    {
        if (OrderedAccounts() is not [{ } first, ..])
        {
            return;
        }

        await _configuration.NotificationCenter.PostAsync(new Shell.MailNotification(
            "gn.test." + Guid.NewGuid().ToString("N"),
            "gnative",
            "This is a test notification.",
            new Shell.NotificationPayload(first.Id, SystemLabel.Inbox, "gn-test"))).ConfigureAwait(false);
    }

    /// <summary>What each account takes on this computer (the Advanced panel's bar).</summary>
    public async Task<IReadOnlyList<CacheUsageItem>> CacheUsageAsync(CancellationToken cancellationToken = default) =>
        [.. (await _store.GetCacheUsageAsync(cancellationToken).ConfigureAwait(false)).Select(usage => new CacheUsageItem(usage.AccountId, usage.TotalBytes))];

    // Labels of a conversation (the sheets)

    /// <summary>Creates a user label (nested under <paramref name="parent"/> when given) and syncs the labels; returns its id.</summary>
    public async Task<string> CreateLabelAsync(string name, string? parent, AccountId account, CancellationToken cancellationToken = default)
    {
        var existing = (await _store.GetLabelsAsync(account, cancellationToken).ConfigureAwait(false)).Select(label => label.Name).ToList();
        var leaf = LabelNameRules.Validate(name, []);
        var full = LabelNameRules.FullName(leaf, parent);
        _ = LabelNameRules.Validate(full, existing);
        var created = await RequireClient(account).CreateLabelAsync(
            new GmailLabel { Name = full, MessageListVisibility = "show", LabelListVisibility = "labelShow" },
            cancellationToken).ConfigureAwait(false);
        if (Sync(account) is { } sync)
        {
            _ = await BestEffort(() => sync.SyncNowAsync(cancellationToken)).ConfigureAwait(false);
        }

        return created.Id ?? full;
    }

    /// <summary>Renames a user label and, as Gmail expects, every label nested under it ("Old/Child" becomes "New/Child").</summary>
    public async Task RenameLabelAsync(string id, string name, AccountId account, CancellationToken cancellationToken = default)
    {
        var labels = await _store.GetLabelsAsync(account, cancellationToken).ConfigureAwait(false);
        var current = labels.FirstOrDefault(label => label.Id == id && label.Kind == LabelKind.User) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
        var leaf = LabelNameRules.Validate(name, [], current.Name);
        var plan = LabelNameRules.RenamePlan([.. labels.Where(label => label.Kind == LabelKind.User).Select(label => (label.Id, label.Name))], id, leaf);
        var client = RequireClient(account);
        foreach (var item in plan)
        {
            var remote = await client.GetLabelAsync(item.Id, cancellationToken).ConfigureAwait(false);
            _ = await client.UpdateLabelAsync(remote with { Name = item.Name }, cancellationToken).ConfigureAwait(false);
        }

        if (Sync(account) is { } sync)
        {
            _ = await BestEffort(() => sync.SyncNowAsync(cancellationToken)).ConfigureAwait(false);
        }
    }

    /// <summary>Deletes a user label from Gmail (the conversations stay; they only lose the label).</summary>
    public async Task DeleteLabelAsync(string id, AccountId account, CancellationToken cancellationToken = default)
    {
        await RequireClient(account).DeleteLabelAsync(id, cancellationToken).ConfigureAwait(false);
        if (Sync(account) is { } sync)
        {
            _ = await BestEffort(() => sync.SyncNowAsync(cancellationToken)).ConfigureAwait(false);
        }
    }
}
