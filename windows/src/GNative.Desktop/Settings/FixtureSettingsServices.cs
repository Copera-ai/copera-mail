using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Preferences;

namespace GNative.Desktop.Settings;

/// <summary>Signatures and templates in memory, fictitious.</summary>
public sealed class FixtureSettingsLibrary : ISettingsLibrary
{
    private readonly List<Signature> _signatures;
    private readonly List<Template> _templates;

    public FixtureSettingsLibrary(bool seeded = true)
    {
        _signatures = seeded
            ?
            [
                new Signature("Personal", "sig-personal", RichTextLite.Html("Lia Moreno\nlia@personal.example"), 0),
                new Signature("Nodo", "sig-nodo", RichTextLite.Html("Lia Moreno, Product\nNodo"), 1),
            ]
            : [];
        _templates = seeded
            ?
            [
                new Template("Meeting follow-up", "tpl-follow", "Following up on our meeting", RichTextLite.Html("Hi,\nThanks for your time today."), position: 0),
                new Template("Invoice reminder", "tpl-invoice", "Invoice reminder", RichTextLite.Html("Hello,\nA friendly reminder about the open invoice."), position: 1),
            ]
            : [];
    }

    public Task<IReadOnlyList<Signature>> SignaturesAsync() => Task.FromResult<IReadOnlyList<Signature>>([.. _signatures.OrderBy(item => item.Position)]);

    public Task SaveAsync(Signature signature)
    {
        ArgumentNullException.ThrowIfNull(signature);
        Upsert(_signatures, signature, item => item.Id);
        return Task.CompletedTask;
    }

    public Task DeleteSignatureAsync(string id)
    {
        _signatures.RemoveAll(item => item.Id == id);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Template>> TemplatesAsync() => Task.FromResult<IReadOnlyList<Template>>([.. _templates.OrderBy(item => item.Position)]);

    public Task SaveAsync(Template item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Upsert(_templates, item, entry => entry.Id);
        return Task.CompletedTask;
    }

    public Task DeleteTemplateAsync(string id)
    {
        _templates.RemoveAll(item => item.Id == id);
        return Task.CompletedTask;
    }

    private static void Upsert<T>(List<T> list, T item, Func<T, string> id)
    {
        var index = list.FindIndex(existing => id(existing) == id(item));
        if (index >= 0)
        {
            list[index] = item;
        }
        else
        {
            list.Add(item);
        }
    }
}

/// <summary>The accounts' side of Settings over fictitious data.</summary>
public sealed class FixtureAccountAdmin : IAccountAdmin
{
    private static readonly string[] LabelNames = ["Incidents", "Invoices", "Receipts", "Travel"];
    private readonly Dictionary<AccountId, List<FilterItem>> _filters;

    public FixtureAccountAdmin(IReadOnlyDictionary<AccountId, IReadOnlyList<FilterItem>>? filters = null)
    {
        _filters = filters?.ToDictionary(pair => pair.Key, pair => pair.Value.ToList()) ?? [];
    }

    public List<AccountId> Removed { get; } = [];

    /// <summary>The <c>revokeAccess</c> choice of each removal, in order.</summary>
    public List<bool> RevokedOnRemove { get; } = [];

    public List<string> Log { get; } = [];

    /// <summary>When set, saving and deleting a filter throw (the failure messages of the page).</summary>
    public bool FailWrites { get; set; }

    public Task<IReadOnlyList<FilterItem>> FiltersAsync(AccountId account) =>
        Task.FromResult<IReadOnlyList<FilterItem>>(_filters.TryGetValue(account, out var list) ? [.. list] : []);

    public Task<IReadOnlyList<LabelItem>> LabelsAsync(AccountId account) =>
        Task.FromResult<IReadOnlyList<LabelItem>>([.. LabelNames.Select(name => new LabelItem("label-" + name.ToLowerInvariant(), name))]);

    public Task<FilterItem> SaveFilterAsync(FilterDraft draft, string? replacing, AccountId account)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (FailWrites)
        {
            throw new InvalidOperationException("The filter could not be saved.");
        }

        var item = new FilterItem(replacing ?? Guid.NewGuid().ToString("D"), draft);
        if (!_filters.TryGetValue(account, out var list))
        {
            list = [];
            _filters[account] = list;
        }

        var index = list.FindIndex(existing => existing.Id == replacing);
        if (index >= 0)
        {
            list[index] = item;
        }
        else
        {
            list.Add(item);
        }

        return Task.FromResult(item);
    }

    public Task DeleteFilterAsync(string id, AccountId account)
    {
        if (FailWrites)
        {
            throw new InvalidOperationException("The filter could not be deleted.");
        }

        if (_filters.TryGetValue(account, out var list))
        {
            list.RemoveAll(item => item.Id == id);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<CacheUsageItem>> CacheUsageAsync() => Task.FromResult<IReadOnlyList<CacheUsageItem>>(
    [
        new(new AccountId("fixture-personal"), 900_000_000),
        new(new AccountId("fixture-nodo"), 700_000_000),
        new(new AccountId("fixture-atelier"), 200_000_000),
    ]);

    public Task ResetCacheAsync() => Record("resetCache");

    public Task ResetFavoritesAsync() => Record("resetFavorites");

    public Task RetryFailedActionsAsync() => Record("retryFailedActions");

    public Task TestPushAsync() => Record("testPush");

    public Task RemoveAccountAsync(AccountId account, bool revokeAccess)
    {
        Removed.Add(account);
        RevokedOnRemove.Add(revokeAccess);
        return Task.CompletedTask;
    }

    public Task ReauthenticateAsync(AccountId account) => Record("reauthenticate");

    private Task Record(string entry)
    {
        Log.Add(entry);
        return Task.CompletedTask;
    }
}

/// <summary>AI configuration over fictitious data. Keys are kept in memory only.</summary>
public sealed class FixtureAiSettings : IAiSettings
{
    private readonly HashSet<AIProvider> _keys = [];

    public bool ClaudeReady { get; set; } = true;

    public ConnectionResult Result { get; set; } = ConnectionResult.Ok("claude-sonnet-5-5", 1.2);

    public Task<IReadOnlyList<CliInfo>> CliInfoAsync() => Task.FromResult<IReadOnlyList<CliInfo>>(
    [
        new(CliTool.Claude, ClaudeReady ? CliState.Ready : CliState.NotFound, ClaudeReady ? @"C:\Users\lia\AppData\Roaming\npm\claude.cmd" : null, string.Empty),
        new(CliTool.Codex, CliState.NotFound, null, "codex wasn’t found."),
    ]);

    public Task LocateAsync(CliTool tool, string? path) => Task.CompletedTask;

    public bool HasKey(AIProvider provider) => _keys.Contains(provider);

    public void SaveKey(string key, AIProvider provider) => _keys.Add(provider);

    public void RemoveKey(AIProvider provider) => _keys.Remove(provider);

    public Task<IReadOnlyList<ModelOption>> ModelsAsync(AIPreferences preferences) => Task.FromResult<IReadOnlyList<ModelOption>>(
    [
        ModelOption.Default,
        new("claude-sonnet-5-5", "Claude Sonnet 5.5"),
        new("claude-opus-5-5", "Claude Opus 5.5"),
    ]);

    public Task<ConnectionResult> TestConnectionAsync(AIPreferences preferences) => Task.FromResult(Result);
}

/// <summary>Windows settings that do nothing (tests, fixtures): the default reader is another program.</summary>
public sealed class FixtureSystemSettings : ISystemSettings
{
    public List<string> Log { get; } = [];

    public DefaultMailReader CurrentMailReader() => new("Mail", IsGNative: false);

    public void OpenDefaultApps() => Log.Add("defaultApps");

    public void OpenNotificationSettings() => Log.Add("notificationSettings");

    public void PlayNewMailSound() => Log.Add("sound");
}
