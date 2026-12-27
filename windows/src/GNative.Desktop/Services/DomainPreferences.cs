using System.Text.Json;
using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Views;

namespace GNative.Desktop.Services;

/// <summary>
/// What the app services read from the preferences (<c>gn.pref.*</c>): the rail order, label favourites, the notification settings
/// and the saved views (DomainPreferences in Preferences.swift). The panels themselves live in <see cref="PreferencesStore"/>.
/// </summary>
public sealed class DomainPreferences
{
    public const string AccountOrderKey = "gn.pref.account-order";

    private readonly IPreferencesBackend _backend;

    public DomainPreferences(PreferencesStore store, IPreferencesBackend backend, AccountViewStore views)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(views);
        Store = store;
        _backend = backend;
        Views = views;
    }

    public PreferencesStore Store { get; }

    /// <summary>The saved views of the rail (<c>views.json</c>).</summary>
    public AccountViewStore Views { get; }

    /// <summary>The rail order, by stable id.</summary>
    public IReadOnlyList<AccountId> AccountOrder
    {
        get
        {
            try
            {
                var json = _backend.Read(AccountOrderKey);
                return json is null ? [] : [.. (JsonSerializer.Deserialize<string[]>(json) ?? []).Select(id => new AccountId(id))];
            }
            catch (JsonException)
            {
                return [];
            }
        }

        set => _backend.Write(AccountOrderKey, JsonSerializer.Serialize(value.Select(id => id.Value).ToArray()));
    }

    public const string OnboardingKey = "gn.pref.onboarding-completed";

    /// <summary>The first-run flow ran to its end (or was left with "Not Now") once; it only opens again when there is no account.</summary>
    public bool OnboardingCompleted
    {
        get => _backend.Read(OnboardingKey) == "true";
        set => _backend.Write(OnboardingKey, value ? "true" : "false");
    }

    /// <summary>"Download messages in the background" (Settings, Advanced); on by default.</summary>
    public bool DownloadInBackground => Store.App.Advanced.DownloadInBackground;

    /// <summary>"Mark as read" of the Reading panel and its delay.</summary>
    public (MarkReadPolicy Policy, TimeSpan Delay) MarkRead =>
        (Store.App.Reading.MarkRead, TimeSpan.FromSeconds(Math.Max(0, Store.App.Reading.MarkReadDelaySeconds)));

    /// <summary>The items in the saved account order; ones not in it follow in their given order.</summary>
    public IReadOnlyList<T> Ordered<T>(IEnumerable<T> accounts, Func<T, AccountId> id)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(id);
        var rank = new Dictionary<AccountId, int>();
        var order = AccountOrder;
        for (var index = 0; index < order.Count; index++)
        {
            _ = rank.TryAdd(order[index], index);
        }

        return
        [
            .. accounts.Select((item, offset) => (item, offset))
                .OrderBy(pair => rank.TryGetValue(id(pair.item), out var value) ? value : int.MaxValue)
                .ThenBy(pair => pair.offset)
                .Select(pair => pair.item),
        ];
    }

    /// <summary>The "Banner button" choice: the primary button of a new-mail notification.</summary>
    public BannerAction BannerAction => Store.App.Notifications.BannerAction;

    /// <summary>Whether a new message of <paramref name="account"/> may notify now: the global switch, the account's "Notify me about" and the schedule.</summary>
    public bool NotificationsAllowed(AccountId account, DateTimeOffset at, TimeZoneInfo? zone = null)
    {
        var global = Store.App.Notifications;
        if (!global.Enabled || Store.Account(account).Notify == NotifyScope.None)
        {
            return false;
        }

        if (!global.Schedule.Enabled)
        {
            return true;
        }

        var local = TimeZoneInfo.ConvertTime(at, zone ?? TimeZoneInfo.Local);
        var weekday = (int)local.DayOfWeek + 1; // 1 is Sunday, as the Mac's calendar numbers them.
        var minute = (local.Hour * 60) + local.Minute;
        return global.Schedule.Weekdays.Contains(weekday) && minute >= global.Schedule.StartMinute && minute < global.Schedule.EndMinute;
    }

    /// <summary>The account's own switch: off is "Notify me about: None", on goes back to Inbox.</summary>
    public void SetNotificationsEnabled(bool enabled, AccountId account) =>
        Store.SetAccount(
            account,
            value => !enabled ? value with { Notify = NotifyScope.None } : value.Notify == NotifyScope.None ? value with { Notify = NotifyScope.Inbox } : value);

    public void ForgetNotificationSetting(AccountId account) => Store.ForgetAccount(account);

    public bool IsFavorite(string label, AccountId account) => Store.App.List.Favorites.Contains(FavoriteMailbox.Label(account, label));

    public void SetFavorite(bool favorite, string label, AccountId account)
    {
        var item = FavoriteMailbox.Label(account, label);
        Store.Update(app =>
        {
            var current = app.List.Favorites.Where(entry => entry != item).ToList();
            if (favorite)
            {
                current.Add(item);
            }

            return app with { List = app.List with { Favorites = Core.Model.ValueList.ToValueList(current) } };
        });
    }
}
