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

    public List<AccountId> Removed { get; } = [];

    public List<string> Log { get; } = [];

    public Task<IReadOnlyList<LabelItem>> LabelsAsync(AccountId account) =>
        Task.FromResult<IReadOnlyList<LabelItem>>([.. LabelNames.Select(name => new LabelItem("label-" + name.ToLowerInvariant(), name))]);

    public Task<IReadOnlyList<CacheUsageItem>> CacheUsageAsync() => Task.FromResult<IReadOnlyList<CacheUsageItem>>(
    [
        new(new AccountId("fixture-personal"), 900_000_000),
        new(new AccountId("fixture-nodo"), 700_000_000),
        new(new AccountId("fixture-atelier"), 200_000_000),
    ]);

    /// <summary>What the account page shows under Mailbox (a download in flight, as a Gmail with thousands of messages first syncs).</summary>
    public AccountMailboxSummary? Summary { get; set; } = new()
    {
        AllMailMessages = 44_904,
        InboxMessages = 12_480,
        InboxUnread = 1_284,
        DownloadedMessages = 4_200,
        Download = new MailboxDownload(4_200, 44_904),
        LastSync = DateTimeOffset.UtcNow.AddMinutes(-2),
        StorageBytes = 214_000_000,
    };

    /// <summary>Whether each reading asked for the storage, in order (tests).</summary>
    public List<bool> SummaryReads { get; } = [];

    private readonly System.Threading.Channels.Channel<AccountId> _pulses = System.Threading.Channels.Channel.CreateUnbounded<AccountId>();

    public Task<AccountMailboxSummary?> MailboxSummaryAsync(AccountId account, bool includeStorage)
    {
        lock (SummaryReads)
        {
            SummaryReads.Add(includeStorage);
        }

        return Task.FromResult(Summary);
    }

    /// <summary>Moves the account's numbers: the page reads them again (tests). Fixtures never move by themselves.</summary>
    public void Pulse(AccountId account) => _pulses.Writer.TryWrite(account);

    public async IAsyncEnumerable<AccountId> MailboxUpdatesAsync(AccountId account, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellation)
    {
        await foreach (var moved in _pulses.Reader.ReadAllAsync(cancellation).ConfigureAwait(false))
        {
            if (moved == account)
            {
                yield return moved;
            }
        }
    }

    public Task ResetCacheAsync() => Record("resetCache");

    public Task ResetFavoritesAsync() => Record("resetFavorites");

    public Task RetryFailedActionsAsync() => Record("retryFailedActions");

    public Task TestPushAsync() => Record("testPush");

    public Task RemoveAccountAsync(AccountId account)
    {
        Removed.Add(account);
        return Task.CompletedTask;
    }

    /// <summary>The password of each update, in order (fictitious values in tests).</summary>
    public List<(AccountId Account, string Password)> PasswordUpdates { get; } = [];

    public Task UpdateAppPasswordAsync(AccountId account, string password)
    {
        PasswordUpdates.Add((account, password));
        return Record("updateAppPassword");
    }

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
