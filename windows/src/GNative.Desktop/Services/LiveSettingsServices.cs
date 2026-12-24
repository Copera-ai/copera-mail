using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using GNative.Core.AI;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Preferences;
using GNative.Core.Store;
using GNative.Desktop.Settings;
using CorePrefs = GNative.Core.Preferences;

namespace GNative.Desktop.Services;

/// <summary>DPAPI (CurrentUser) for the AI key files, with its own entropy so the token files and the key files cannot open each other.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiBlobProtector : IBlobProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("gnative.ai.v1");

    public byte[] Protect(byte[] plain)
    {
        ArgumentNullException.ThrowIfNull(plain);
        return ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
    }

    public byte[] Unprotect(byte[] protectedBytes)
    {
        ArgumentNullException.ThrowIfNull(protectedBytes);
        return ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
    }
}

/// <summary>Signatures and templates over the mail store.</summary>
public sealed class LiveSettingsLibrary(MailStore store) : ISettingsLibrary
{
    public Task<IReadOnlyList<Signature>> SignaturesAsync() => store.GetSignaturesAsync();

    public Task SaveAsync(Signature signature) => store.SaveSignatureAsync(signature);

    public Task DeleteSignatureAsync(string id) => store.DeleteSignatureAsync(id);

    public Task<IReadOnlyList<Template>> TemplatesAsync() => store.GetTemplatesAsync();

    public Task SaveAsync(Template item) => store.SaveTemplateAsync(item);

    public Task DeleteTemplateAsync(string id) => store.DeleteTemplateAsync(id);
}

/// <summary>Settings' account administration over <see cref="AppServices"/>. Removing an account is local by default and never calls users.stop.</summary>
public sealed class LiveAccountAdmin(AppServices services) : IAccountAdmin
{
    public Task<IReadOnlyList<FilterItem>> FiltersAsync(AccountId account) => services.FiltersAsync(account);

    public Task<IReadOnlyList<LabelItem>> LabelsAsync(AccountId account) => services.SettingsLabelsAsync(account);

    public Task<FilterItem> SaveFilterAsync(FilterDraft draft, string? replacing, AccountId account) => services.SaveFilterAsync(draft, replacing, account);

    public Task DeleteFilterAsync(string id, AccountId account) => services.DeleteFilterAsync(id, account);

    public Task<IReadOnlyList<CacheUsageItem>> CacheUsageAsync() => services.CacheUsageAsync();

    public Task ResetCacheAsync() => services.ResetCacheAsync();

    public Task ResetFavoritesAsync()
    {
        services.Preferences.Store.Update(app => app with { List = app.List with { Favorites = ValueList<FavoriteMailbox>.Empty } });
        services.Hub.Publish(services.OrderedAccounts().Select(account => account.Id));
        return Task.CompletedTask;
    }

    public Task RetryFailedActionsAsync()
    {
        services.RetryFailedActions();
        return Task.CompletedTask;
    }

    public Task TestPushAsync() => services.PostTestNotificationAsync();

    public Task RemoveAccountAsync(AccountId account, bool revokeAccess) => services.RemoveAccountAsync(account, revokeAccess);

    public Task ReauthenticateAsync(AccountId account) => services.ReauthenticateAsync(account);
}

/// <summary>AI keys (DPAPI files) and the command-line agents, for Settings, AI.</summary>
public sealed class LiveAiSettings(IApiKeyStore keys, AgentSearch search, HttpClient http, ModelCatalog catalog) : IAiSettings
{
    public async Task<IReadOnlyList<CliInfo>> CliInfoAsync()
    {
        var reports = await LocalAgents.InspectAsync(search).ConfigureAwait(false);
        return
        [
            .. reports.Select(report => new CliInfo(
                report.Kind == AgentKind.Claude ? CliTool.Claude : CliTool.Codex,
                report.State switch
                {
                    AgentState.ReadyState => CliState.Ready,
                    AgentState.NotSignedInState => CliState.NotSignedIn,
                    AgentState.NotFoundState => CliState.NotFound,
                    _ => CliState.Problem,
                },
                report.Path,
                report.Describe())),
        ];
    }

    public Task LocateAsync(CliTool tool, string? path)
    {
        search.SetManualPath(tool == CliTool.Claude ? AgentKind.Claude : AgentKind.Codex, path);
        search.RefreshSearchCache();
        return Task.CompletedTask;
    }

    public bool HasKey(AIProvider provider) => IdOf(provider) is { } id && keys.Load(id) is not null;

    public void SaveKey(string key, AIProvider provider)
    {
        if (IdOf(provider) is { } id && key.Trim().Length > 0)
        {
            keys.Save(new ApiKey(key.Trim()), id);
        }
    }

    public void RemoveKey(AIProvider provider)
    {
        if (IdOf(provider) is { } id)
        {
            keys.Delete(id);
        }
    }

    public async Task<IReadOnlyList<ModelOption>> ModelsAsync(AIPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (KindOf(preferences.Provider) is not { } kind)
        {
            return [ModelOption.Default];
        }

        var config = new ListConfig(
            kind,
            preferences.CompatibleBaseUrl.Length == 0 ? null : preferences.CompatibleBaseUrl,
            IdOf(preferences.Provider) is { } id ? keys.Load(id) : null);
        try
        {
            var list = await catalog.ModelsAsync(config).ConfigureAwait(false);
            return [ModelOption.Default, .. list.Models.Select(model => new ModelOption(model.Id, model.DisplayName))];
        }
        catch (AIException)
        {
            return [ModelOption.Default];
        }
    }

    public async Task<ConnectionResult> TestConnectionAsync(AIPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        try
        {
            var started = DateTimeOffset.UtcNow;
            var provider = await AIProviderFactory.MakeAsync(ChoiceOf(preferences), keys, search, http).ConfigureAwait(false);
            if (provider is null)
            {
                return ConnectionResult.Failed("Not set up: add a key or sign in to the command-line tool.");
            }

            var model = await provider.TestAsync().ConfigureAwait(false);
            return ConnectionResult.Ok(model, (DateTimeOffset.UtcNow - started).TotalSeconds);
        }
        catch (AIException error)
        {
            return ConnectionResult.Failed(error.Message);
        }
    }

    /// <summary>The choice the preferences describe (the same mapping the composer uses to draft).</summary>
    public static AIProviderChoice ChoiceOf(AIPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var model = preferences.Model.Length == 0 ? null : preferences.Model;
        return preferences.Provider switch
        {
            AIProvider.Anthropic => AIProviderChoice.Anthropic(model),
            AIProvider.Openai => AIProviderChoice.OpenAI(model),
            AIProvider.OpenAICompatible => AIProviderChoice.OpenAICompatible(preferences.CompatibleBaseUrl, model ?? string.Empty),
            AIProvider.ClaudeCode or AIProvider.LocalAgent => AIProviderChoice.ClaudeCli(model),
            AIProvider.Codex => AIProviderChoice.CodexCli(model),
            _ => AIProviderChoice.None,
        };
    }

    private static string? IdOf(AIProvider provider) => provider switch
    {
        AIProvider.Anthropic => AIProviderFactory.AnthropicId,
        AIProvider.Openai => AIProviderFactory.OpenAIId,
        AIProvider.OpenAICompatible => AIProviderFactory.OpenAICompatibleId,
        _ => null,
    };

    private static ProviderKind? KindOf(AIProvider provider) => provider switch
    {
        AIProvider.Anthropic => ProviderKind.Anthropic,
        AIProvider.Openai => ProviderKind.OpenAI,
        AIProvider.OpenAICompatible => ProviderKind.OpenAICompatible,
        AIProvider.ClaudeCode or AIProvider.LocalAgent => ProviderKind.ClaudeCli,
        AIProvider.Codex => ProviderKind.CodexCli,
        _ => null,
    };
}
