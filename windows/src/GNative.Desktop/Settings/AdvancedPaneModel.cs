using System.Globalization;
using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Design;
using GNative.Desktop.Mail;
using GNative.Desktop.ViewModels;
using GNative.Updates;

namespace GNative.Desktop.Settings;

public enum Maintenance
{
    ResetFavorites,
    ResetCache,
}

/// <summary>One account's slice of the cache bar.</summary>
public sealed record CacheSlice(RailAccount Account, long Bytes, double Share, AccountTint Tint);

/// <summary>The Advanced panel: cache usage, maintenance, troubleshooting and updates.</summary>
public sealed class AdvancedPaneModel : ObservableObject
{
    private readonly SettingsModel _settings;
    private IReadOnlyList<CacheUsageItem> _usage = [];
    private Maintenance? _confirm;
    private string? _done;

    public AdvancedPaneModel(SettingsModel settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    private IAccountAdmin Admin => _settings.Services.Accounts;

    public Maintenance? Confirm
    {
        get => _confirm;
        set => Set(ref _confirm, value);
    }

    /// <summary>The line under "Troubleshooting" once an action ran.</summary>
    public string? Done => _done;

    public string ConfirmTitle => _confirm == Maintenance.ResetCache ? "Reset the cache?" : "Reset favorites?";

    public string ConfirmButton => _confirm == Maintenance.ResetCache ? "Reset Cache" : "Reset Favorites";

    public string ConfirmMessage => _confirm == Maintenance.ResetCache
        ? "Copera Mail deletes its local copy of your mail and downloads it again. Nothing is deleted from Google."
        : "The sidebar favorites go back to the standard list.";

    /// <summary>The slices of the bar, in rail order, for the accounts that have a number.</summary>
    public IReadOnlyList<CacheSlice> Slices
    {
        get
        {
            var items = _settings.Accounts
                .Select(account => (Account: account, Usage: _usage.FirstOrDefault(item => item.Account == account.Id)))
                .Where(pair => pair.Usage is not null)
                .Select(pair => (pair.Account, Bytes: pair.Usage!.Bytes))
                .ToList();
            var shares = ByteText.Shares([.. items.Select(item => item.Bytes)]);
            return [.. items.Select((item, index) => new CacheSlice(item.Account, item.Bytes, shares[index], _settings.Tint(item.Account.Id)))];
        }
    }

    public string TotalText => ByteText.Text(Slices.Sum(slice => slice.Bytes));

    public string UpdateLine
    {
        get
        {
            var service = _settings.Services.Updates;
            return service is null
                ? string.Empty
                : UpdateStatusText.Make(service.CurrentVersion ?? _settings.Version, service.Status.LastChecked, DateTimeOffset.Now);
        }
    }

    public bool CanCheckForUpdates => _settings.Services.Updates is { } service
        && service.Status.Phase is not (UpdatePhase.Unavailable or UpdatePhase.Checking or UpdatePhase.Downloading);

    public bool HasUpdates => _settings.Services.Updates is not null;

    public async Task LoadAsync()
    {
        _usage = await Admin.CacheUsageAsync();
        Raise(nameof(Slices));
        Raise(nameof(TotalText));
    }

    public async Task CheckForUpdatesAsync()
    {
        if (_settings.Services.Updates is { } service)
        {
            await service.CheckAsync();
            Raise(nameof(UpdateLine));
            Raise(nameof(CanCheckForUpdates));
        }
    }

    public async Task RunAsync(string message, Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        await work();
        _done = message;
        Raise(nameof(Done));
    }

    public Task RetryFailedActionsAsync() => RunAsync("Retrying failed actions.", Admin.RetryFailedActionsAsync);

    public Task TestPushAsync() => RunAsync("Test notification requested.", Admin.TestPushAsync);

    /// <summary>The confirmed reset: the cache is dropped and counted again, or the favorites go back to the standard list.</summary>
    public async Task PerformResetAsync()
    {
        var kind = _confirm;
        Confirm = null;
        if (kind == Maintenance.ResetCache)
        {
            await Admin.ResetCacheAsync();
            await LoadAsync();
        }
        else if (kind == Maintenance.ResetFavorites)
        {
            _settings.Edit(app => app with { List = app.List with { Favorites = FavoriteMailbox.Factory } });
            await Admin.ResetFavoritesAsync();
        }
    }
}

/// <summary>The text under "Check for Updates…": the running version and when the feed last answered.</summary>
public static class UpdateStatusText
{
    public static string Make(string version, DateTimeOffset? lastChecked, DateTimeOffset now) =>
        $"Version {version} · Last checked: {Checked(lastChecked, now)}";

    private static string Checked(DateTimeOffset? date, DateTimeOffset now)
    {
        if (date is not { } value)
        {
            return "never";
        }

        var local = value.ToLocalTime();
        var time = local.ToString("t", CultureInfo.CurrentCulture);
        var today = now.ToLocalTime().Date;
        if (local.Date == today)
        {
            return $"today at {time}";
        }

        return local.Date == today.AddDays(-1)
            ? $"yesterday at {time}"
            : $"{local.ToString("d", CultureInfo.CurrentCulture)} at {time}";
    }
}
