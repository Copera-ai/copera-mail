using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Design;
using GNative.Desktop.Mail;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Settings;

/// <summary>
/// Settings state: which panel is open and the preferences it edits. The account bar defines the scope; every control writes to the
/// <see cref="PreferencesStore"/> (or the account's colour) at once, so the main window follows without a "Save".
/// </summary>
public sealed class SettingsModel : ObservableObject
{
    private readonly Func<IReadOnlyList<RailAccount>> _accounts;
    private readonly Dictionary<AccountId, int> _filterCounts = [];
    private AccountScope _scope = AccountScope.All;
    private AppPane _appPane = AppPane.General;
    private AccountPage _accountPage = AccountPage.Account;
    private string _search = string.Empty;

    public SettingsModel(PreferencesStore preferences, AccountColorStore colors, SettingsServices services, Func<IReadOnlyList<RailAccount>> accounts)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(colors);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(accounts);
        Preferences = preferences;
        Colors = colors;
        Services = services;
        _accounts = accounts;
    }

    public PreferencesStore Preferences { get; }

    public AccountColorStore Colors { get; }

    public SettingsServices Services { get; }

    /// <summary>"+" in the account bar. The app wires it to the sign-in.</summary>
    public Action OnAddAccount { get; set; } = () => { };

    /// <summary>The app version shown at the foot of the menu.</summary>
    public string Version { get; init; } = "0.1.0";

    public AccountScope Scope
    {
        get => _scope;
        private set
        {
            if (Set(ref _scope, value))
            {
                Raise(nameof(SelectedAccount));
                Raise(nameof(ContentTitle));
                Raise(nameof(MenuTitle));
                Raise(nameof(MenuSubtitle));
                Raise(nameof(ShowsAccountPages));
            }
        }
    }

    public AppPane AppPane
    {
        get => _appPane;
        set
        {
            if (Set(ref _appPane, value))
            {
                Raise(nameof(ContentTitle));
            }
        }
    }

    public AccountPage AccountPage
    {
        get => _accountPage;
        set
        {
            if (Set(ref _accountPage, value))
            {
                Raise(nameof(ContentTitle));
            }
        }
    }

    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value))
            {
                Raise(nameof(VisiblePanes));
            }
        }
    }

    public IReadOnlyList<RailAccount> Accounts => _accounts();

    public IReadOnlyList<AppPane> VisiblePanes => [.. Enum.GetValues<AppPane>().Where(pane => pane.Matches(_search))];

    /// <summary>An account is selected: the menu shows its pages instead of the panels.</summary>
    public bool ShowsAccountPages => SelectedAccount is not null;

    public RailAccount? SelectedAccount =>
        _scope.Account is { } id ? Accounts.FirstOrDefault(account => account.Id == id) : null;

    public string ContentTitle => ShowsAccountPages ? AccountPage.Title() : AppPane.Title();

    public string MenuTitle => SelectedAccount?.Name ?? "Settings";

    public string MenuSubtitle => SelectedAccount?.Email ?? "All accounts";

    /// <summary>Number of filters per account, shown beside "Filters" once loaded.</summary>
    public int? FilterCount(AccountId account) => _filterCounts.TryGetValue(account, out var count) ? count : null;

    public void SetFilterCount(AccountId account, int count)
    {
        _filterCounts[account] = count;
        Raise(nameof(FilterCount));
    }

    public AccountTint Tint(AccountId account) => Colors.Tint(account) ?? Colors.EnsureTint(account);

    /// <summary>Selects what the account bar points at. A view has no page of its own: Settings shows the app panels for it.</summary>
    public void Select(AccountScope scope)
    {
        Scope = scope.Account is null ? AccountScope.All : scope;
        Search = string.Empty;
    }

    /// <summary>Opens Settings on a scope from elsewhere (the account's context menu: "Account Settings…").</summary>
    public void Show(AccountScope scope, AccountPage page = AccountPage.Account)
    {
        Select(scope);
        AccountPage = page;
    }

    public void Edit(Func<AppPreferences, AppPreferences> edit) => Preferences.Update(edit);

    public void EditAccount(AccountId account, Func<AccountPreferences, AccountPreferences> edit) => Preferences.SetAccount(account, edit);

    public async Task RemoveSelectedAccountAsync(bool revokeAccess = false)
    {
        if (_scope.Account is not { } id)
        {
            return;
        }

        await Services.Accounts.RemoveAccountAsync(id, revokeAccess);
        Preferences.ForgetAccount(id);
        Colors.RemoveTint(id);
        Select(AccountScope.All);
    }
}
