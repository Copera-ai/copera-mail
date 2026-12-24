using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Preferences;
using GNative.Updates;

namespace GNative.Desktop.Settings;

/// <summary>A user label of an account, as the filter editor offers it.</summary>
public sealed record LabelItem(string Id, string Name);

/// <summary>A Gmail filter of an account: its id and what the editor shows.</summary>
public sealed record FilterItem(string Id, FilterDraft Draft);

/// <summary>What one account takes on this computer.</summary>
public sealed record CacheUsageItem(AccountId Account, long Bytes);

/// <summary>The local library: signatures and templates (the store).</summary>
public interface ISettingsLibrary
{
    Task<IReadOnlyList<Signature>> SignaturesAsync();

    Task SaveAsync(Signature signature);

    Task DeleteSignatureAsync(string id);

    Task<IReadOnlyList<Template>> TemplatesAsync();

    Task SaveAsync(Template item);

    Task DeleteTemplateAsync(string id);
}

/// <summary>
/// What Settings asks of the accounts: Gmail filters and labels, the cache, maintenance, sign-in. The live implementation sits over the
/// Gmail client and the store; <see cref="FixtureAccountAdmin"/> answers the screenshots and <c>--fixtures</c>.
/// </summary>
public interface IAccountAdmin
{
    Task<IReadOnlyList<FilterItem>> FiltersAsync(AccountId account);

    Task<IReadOnlyList<LabelItem>> LabelsAsync(AccountId account);

    Task<FilterItem> SaveFilterAsync(FilterDraft draft, string? replacing, AccountId account);

    Task DeleteFilterAsync(string id, AccountId account);

    Task<IReadOnlyList<CacheUsageItem>> CacheUsageAsync();

    Task ResetCacheAsync();

    Task ResetFavoritesAsync();

    Task RetryFailedActionsAsync();

    Task TestPushAsync();

    Task RemoveAccountAsync(AccountId account, bool revokeAccess);

    Task ReauthenticateAsync(AccountId account);
}

public enum CliTool
{
    Claude,
    Codex,
}

public enum CliState
{
    Ready,
    NotSignedIn,
    NotFound,
    Problem,
}

/// <summary>What the search found about a command-line tool.</summary>
public sealed record CliInfo(CliTool Tool, CliState State, string? Path, string Detail);

public sealed record ModelOption(string Id, string Title)
{
    public static ModelOption Default { get; } = new(string.Empty, "Default");
}

public enum ConnectionState
{
    Idle,
    Testing,
    Ok,
    Failed,
}

public sealed record ConnectionResult(ConnectionState State, string Model = "", double Seconds = 0, string Message = "")
{
    public static ConnectionResult Idle { get; } = new(ConnectionState.Idle);

    public static ConnectionResult Testing { get; } = new(ConnectionState.Testing);

    public static ConnectionResult Ok(string model, double seconds) => new(ConnectionState.Ok, model, seconds);

    public static ConnectionResult Failed(string message) => new(ConnectionState.Failed, Message: message);
}

/// <summary>AI configuration backed by the encrypted key files and the CLIs.</summary>
public interface IAiSettings
{
    Task<IReadOnlyList<CliInfo>> CliInfoAsync();

    Task LocateAsync(CliTool tool, string? path);

    bool HasKey(AIProvider provider);

    void SaveKey(string key, AIProvider provider);

    void RemoveKey(AIProvider provider);

    Task<IReadOnlyList<ModelOption>> ModelsAsync(AIPreferences preferences);

    Task<ConnectionResult> TestConnectionAsync(AIPreferences preferences);
}

/// <summary>The program that handles <c>mailto:</c> links now.</summary>
public sealed record DefaultMailReader(string Name, bool IsGNative);

/// <summary>The few Windows things Settings reaches: default apps, notification settings, sounds.</summary>
public interface ISystemSettings
{
    DefaultMailReader CurrentMailReader();

    /// <summary>Windows does not let an app take a default by itself: this opens Settings, Default apps.</summary>
    void OpenDefaultApps();

    void OpenNotificationSettings();

    /// <summary>The new-mail sound (the Windows default one) for the Preview buttons.</summary>
    void PlayNewMailSound();
}

/// <summary>Everything Settings talks to besides the preferences and the colours.</summary>
public sealed record SettingsServices(
    ISettingsLibrary Library,
    IAccountAdmin Accounts,
    IAiSettings Ai,
    ISystemSettings System,
    IUpdateService? Updates = null);
