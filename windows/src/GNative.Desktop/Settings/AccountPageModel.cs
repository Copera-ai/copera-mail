using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Preferences;
using GNative.Desktop.Mail;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Settings;

/// <summary>One account's page: identity, thread colour, notifications and signature (ported from AccountPage.swift).</summary>
public sealed class AccountPageModel : ObservableObject
{
    private readonly SettingsModel _settings;
    private IReadOnlyList<Signature> _signatures = [];
    private bool _reauthenticating;

    public AccountPageModel(SettingsModel settings, RailAccount account)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(account);
        _settings = settings;
        Account = account;
        Colour = new ThreadColourModel(settings, account.Id);
    }

    public RailAccount Account { get; }

    public ThreadColourModel Colour { get; }

    public IReadOnlyList<Signature> Signatures => _signatures;

    public bool NeedsSignIn => Account.Connection == AccountConnection.SignInExpired;

    public bool Reauthenticating => _reauthenticating;

    public AccountPreferences Preferences => _settings.Preferences.Account(Account.Id);

    /// <summary>The description field: what the user set, else the name Google gave.</summary>
    public string Description => Preferences.Description ?? Account.Name;

    public void SetDescription(string value) =>
        _settings.EditAccount(Account.Id, preferences => preferences with { Description = string.IsNullOrEmpty(value) ? null : value });

    public void SetNotify(NotifyScope scope) => _settings.EditAccount(Account.Id, preferences => preferences with { Notify = scope });

    public void SetSound(NotificationSound sound) => _settings.EditAccount(Account.Id, preferences => preferences with { Sound = sound });

    public void SetNewMessageSignature(string? id) =>
        _settings.EditAccount(Account.Id, preferences => preferences with { NewMessageSignatureId = id });

    public void SetReplySignature(string? id) => _settings.EditAccount(Account.Id, preferences => preferences with { ReplySignatureId = id });

    public async Task LoadAsync()
    {
        _signatures = await _settings.Services.Library.SignaturesAsync();
        Raise(nameof(Signatures));
    }

    /// <summary>"Sign in again" in the banner of an account whose sign-in expired.</summary>
    public async Task ReauthenticateAsync()
    {
        _reauthenticating = true;
        Raise(nameof(Reauthenticating));
        try
        {
            await _settings.Services.Accounts.ReauthenticateAsync(Account.Id);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The account keeps its "sign in again" state; the sign-in window already said why.
        }
        finally
        {
            _reauthenticating = false;
            Raise(nameof(Reauthenticating));
        }
    }

    /// <summary>"Edit" next to a signature: Settings goes to the Writing panel, where the signatures are.</summary>
    public void EditSignatures()
    {
        _settings.Select(AccountScope.All);
        _settings.AppPane = AppPane.Writing;
    }
}

/// <summary>The Notifications panel's per-account rows.</summary>
public static class NotificationRows
{
    /// <summary>The switch of an account: on unless the account is set to Off.</summary>
    public static bool IsOn(NotifyScope scope) => scope != NotifyScope.None;

    /// <summary>Switching on restores "All new mail" when it was Off; switching off sets Off. Another scope stays as it is.</summary>
    public static NotifyScope WithSwitch(NotifyScope scope, bool on) => on ? (scope == NotifyScope.None ? NotifyScope.All : scope) : NotifyScope.None;
}

/// <summary>The Shortcuts panel: the chosen set, the keys it lights on the keyboard and the list with Windows strokes.</summary>
public sealed class ShortcutsPaneModel
{
    private static readonly string[] KeyRows = ["`1234567890-=", "QWERTYUIOP[]", "ASDFGHJKL;'", "ZXCVBNM,./"];

    private readonly SettingsModel _settings;

    public ShortcutsPaneModel(SettingsModel settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    public ShortcutSet Set => _settings.Preferences.App.Shortcuts.Set;

    public static IReadOnlyList<string> Rows => KeyRows;

    /// <summary>The keys that do something on their own (no modifier, no chord) in the chosen set.</summary>
    public IReadOnlySet<string> SingleKeys => ShortcutTable.Bindings(Set)
        .Where(binding => binding.IsSingleKey && binding.Then is null)
        .Select(binding => binding.Stroke.Key.ToUpperInvariant())
        .ToHashSet();

    /// <summary>The list: every binding with a name (the account keys are always on and not listed).</summary>
    public IReadOnlyList<ShortcutBinding> Listed => [.. ShortcutTable.Bindings(Set).Where(binding => binding.Command.SettingsTitle is not null)];

    public void Choose(ShortcutSet set) =>
        _settings.Edit(app => app with { Shortcuts = app.Shortcuts with { Set = set } });
}
