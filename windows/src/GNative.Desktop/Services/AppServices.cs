using GNative.Core.Accounts;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Search;
using GNative.Core.Store;
using GNative.Core.Sync;
using GNative.Desktop.Views;

namespace GNative.Desktop.Services;

/// <summary>
/// The layer between the domain and the UI: the store, the accounts, the sync coordinator, notifications and the badge. Nothing here
/// knows XAML. Everything it reports carries the account it belongs to (AppServices.swift). Thread-safe: the UI calls it from its
/// thread and the sync events arrive on the pump's.
/// </summary>
public sealed partial class AppServices : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly AppServicesConfiguration _configuration;
    private readonly MailStore _store;
    private readonly SyncCoordinator _coordinator;
    private readonly DomainPreferences _preferences;
    private readonly TimeProvider _time;
    private readonly HashSet<AccountId> _needsLogin = [];
    private List<Account> _accounts = [];
    private CancellationTokenSource? _pumpStop;
    private Task? _pump;
    private bool _started;

    public AppServices(AppServicesConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        _configuration = configuration;
        _store = configuration.Store;
        _preferences = configuration.Preferences;
        _time = configuration.Time;
        Hub = new UpdateHub(time: _time);
        _coordinator = new SyncCoordinator(configuration.Store, configuration.Clock);
    }

    /// <summary>Fans the data source updates out (the window refreshes on them).</summary>
    public UpdateHub Hub { get; }

    public MailStore Store => _store;

    public DomainPreferences Preferences => _preferences;

    // Lifecycle

    /// <summary>
    /// Loads the accounts, finds their app passwords and starts syncing each. An account without a password is shown as "login
    /// expired" and does not sync until <see cref="UpdateAppPasswordAsync"/>.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_started)
            {
                return;
            }

            _started = true;
            StartPump();
            if (_configuration.SystemEvents is { } source)
            {
                _coordinator.StartMonitoringSystem(source);
            }

            var loaded = _preferences.Ordered(await _store.GetAccountsAsync(cancellationToken).ConfigureAwait(false), account => account.Id);
            lock (_gate)
            {
                _accounts = [.. loaded];
            }

            // Views that name an account that is gone (removed while the app was not looking) lose it.
            _ = _preferences.Views.Prune([.. loaded.Select(account => account.Id)]);
            _configuration.Colors.Retain([.. loaded.Select(account => account.Id)]);
            foreach (var account in loaded)
            {
                await LaunchAsync(account, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _ = _lifecycle.Release();
        }

        await RefreshBadgeAsync().ConfigureAwait(false);
        Hub.Publish(OrderedAccounts().Select(account => account.Id));
    }

    /// <summary>Stops every sync and its connections (app quit). Nothing is told to the other devices.</summary>
    public async Task ShutdownAsync()
    {
        await _coordinator.ShutdownAsync().ConfigureAwait(false);
        var stop = _pumpStop;
        var pump = _pump;
        _pumpStop = null;
        _pump = null;
        if (stop is not null)
        {
            await stop.CancelAsync().ConfigureAwait(false);
        }

        if (pump is not null)
        {
            try
            {
                await pump.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception error) when (error is TimeoutException or OperationCanceledException)
            {
                // The pump ends with the coordinator's stream; stopping does not wait longer.
            }
        }

        stop?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync().ConfigureAwait(false);
        Hub.Dispose();
        _lifecycle.Dispose();
    }

    /// <summary>The coordinator's view: every account offline, some syncing, some needing a login.</summary>
    public GlobalSyncState GlobalState => _coordinator.State;

    public AccountSync? Sync(AccountId id) => _coordinator.SyncFor(id);

    /// <summary>Runs a cycle on every account now (pull to refresh, network back).</summary>
    public void SyncAll() => _coordinator.SyncAll();

    /// <summary>The search over the local index and, for each account, its server.</summary>
    public SearchService CreateSearchService()
    {
        var remotes = new Dictionary<AccountId, IRemoteMessageSearching>();
        foreach (var account in OrderedAccounts())
        {
            if (_coordinator.SyncFor(account.Id) is { } sync)
            {
                remotes[account.Id] = sync;
            }
        }

        return new SearchService(_store, remotes, now: () => _time.GetUtcNow());
    }

    private async Task LaunchAsync(Account account, CancellationToken cancellationToken)
    {
        string? password = null;
        try
        {
            password = _configuration.Credentials.Load(account.Email);
        }
        catch (AppPasswordException)
        {
            // A password that cannot be read is the same as none: the account asks for a new one.
        }

        if (password is null)
        {
            lock (_gate)
            {
                _ = _needsLogin.Add(account.Id);
            }

            return;
        }

        await BeginAsync(account, password, cancellationToken).ConfigureAwait(false);
    }

    private async Task BeginAsync(Account account, string password, CancellationToken cancellationToken)
    {
        StartPump();
        lock (_gate)
        {
            _ = _needsLogin.Remove(account.Id);
        }

        var services = _configuration.MakeServices(account, password, _configuration.SyncConfig, _configuration.Avatars);
        _ = await _coordinator.AddAsync(account, services, cancellationToken).ConfigureAwait(false);
    }

    // Accounts

    /// <summary>Rail order.</summary>
    public IReadOnlyList<Account> OrderedAccounts()
    {
        lock (_gate)
        {
            return [.. _accounts];
        }
    }

    public Account? Account(AccountId id)
    {
        lock (_gate)
        {
            return _accounts.FirstOrDefault(account => account.Id == id);
        }
    }

    /// <summary>Saves a new rail order. <paramref name="ids"/> must be exactly the current accounts.</summary>
    public async Task ReorderAsync(IReadOnlyList<AccountId> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        List<Account> current;
        lock (_gate)
        {
            current = [.. _accounts];
        }

        if (ids.Count != current.Count || !ids.ToHashSet().SetEquals(current.Select(account => account.Id)))
        {
            throw new AppServicesException(AppServicesErrorKind.InvalidOrder);
        }

        var ordered = ids.Select(id => current.First(account => account.Id == id)).ToList();
        _preferences.AccountOrder = ids;
        for (var position = 0; position < ordered.Count; position++)
        {
            if (ordered[position].Position != position)
            {
                ordered[position] = ordered[position] with { Position = position };
                await _store.SaveAccountAsync(ordered[position], cancellationToken).ConfigureAwait(false);
            }
        }

        lock (_gate)
        {
            _accounts = ordered;
        }

        Hub.Publish(ids);
    }

    /// <summary>Stops the account and deletes its rows, its colour and its app password. Nothing is told to Google or to the user's other devices.</summary>
    public async Task RemoveAccountAsync(AccountId id, CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var account = Account(id) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
            await _coordinator.RemoveAsync(id, purge: true, cancellationToken).ConfigureAwait(false);

            // An account that never started (its password is missing) has no worker to purge it.
            await _store.RemoveAccountAsync(id, cancellationToken).ConfigureAwait(false);
            _ = await BestEffort(() =>
            {
                _configuration.Credentials.Delete(account.Email);
                return Task.FromResult(true);
            }).ConfigureAwait(false);
            _configuration.Colors.Remove(id);
            _preferences.ForgetNotificationSetting(id);
            List<AccountId> remaining;
            List<string> gone;
            lock (_gate)
            {
                _accounts = [.. _accounts.Where(candidate => candidate.Id != id)];
                remaining = [.. _accounts.Select(candidate => candidate.Id)];
                _ = _statuses.Remove(id);
                _ = _progress.Remove(id);
                _ = _progressPublishedAt.Remove(id);
                _ = _lastSync.Remove(id);
                _ = _syncActivity.Remove(id);
                _ = _needsLogin.Remove(id);
                if (_watchdogs.Remove(id, out var watchdog))
                {
                    watchdog.Cancel();
                    watchdog.Dispose();
                }

                gone = [.. _delivered.Where(pair => pair.Value.Account == id).Select(pair => pair.Key)];
                foreach (var key in gone)
                {
                    _ = _delivered.Remove(key);
                }
            }

            _preferences.AccountOrder = remaining;

            // The account leaves every view; a view left with fewer than two accounts is deleted.
            _ = _preferences.Views.Prune(remaining);
            await _configuration.NotificationCenter.RemoveAsync(gone).ConfigureAwait(false);
        }
        finally
        {
            _ = _lifecycle.Release();
        }

        await RefreshBadgeAsync().ConfigureAwait(false);
        Hub.Publish([id]);
    }

    /// <summary>"Reset Cache...": every account's local mail is deleted and downloaded again. The accounts, their colours, order and app passwords stay.</summary>
    public async Task ResetCacheAsync(CancellationToken cancellationToken = default)
    {
        var current = OrderedAccounts();
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var account in current)
            {
                await _coordinator.RemoveAsync(account.Id, purge: true, cancellationToken: cancellationToken).ConfigureAwait(false);
                await _store.RemoveAccountAsync(account.Id, cancellationToken).ConfigureAwait(false);
                await _store.SaveAccountAsync(account, cancellationToken).ConfigureAwait(false);
                await LaunchAsync(account, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _ = _lifecycle.Release();
        }

        Hub.Publish(current.Select(account => account.Id));
    }

    // Connecting

    private void ForgetStatus(AccountId id)
    {
        lock (_gate)
        {
            _ = _statuses.Remove(id);
            _ = _progress.Remove(id);
            _ = _progressPublishedAt.Remove(id);
            _ = _needsLogin.Remove(id);
        }
    }

    /// <summary>
    /// The connector the onboarding and Settings use: it verifies an app password against Gmail (IMAP and SMTP) and, on success, adds the
    /// account (saves the password, stores the account with a colour and starts its sync).
    /// </summary>
    public IAccountConnector CreateConnector() => _configuration.MakeConnector(PersistAsync);

    /// <summary>Stores a verified account. An address that is already here reconnects that account instead of adding a second one.</summary>
    internal async Task<Account> PersistAsync(string email, string password, CancellationToken cancellationToken)
    {
        var key = AppPasswordInput.NormalizedEmail(email);
        _configuration.Credentials.Save(key, password);
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        Account result;
        try
        {
            var existing = OrderedAccounts().FirstOrDefault(candidate => AppPasswordInput.NormalizedEmail(candidate.Email) == key);
            if (existing is not null)
            {
                ForgetStatus(existing.Id);
                await _coordinator.RemoveAsync(existing.Id, cancellationToken: cancellationToken).ConfigureAwait(false);
                await BeginAsync(existing, password, cancellationToken).ConfigureAwait(false);
                result = existing;
            }
            else
            {
                var count = OrderedAccounts().Count;
                result = new Account(key, AppPasswordInput.DisplayName(key), count);
                await _store.SaveAccountAsync(result, cancellationToken).ConfigureAwait(false);
                List<AccountId> order;
                lock (_gate)
                {
                    _accounts = [.. _accounts, result];
                    order = [.. _accounts.Select(candidate => candidate.Id)];
                }

                _preferences.AccountOrder = order;
                _configuration.Colors.Assign(result.Id);
                await BeginAsync(result, password, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _ = _lifecycle.Release();
        }

        Hub.Publish([result.Id]);
        return result;
    }

    /// <summary>"Update app password": verifies the new password, stores it and restarts that account's sync. Throws <see cref="AccountConnectorException"/>.</summary>
    public async Task UpdateAppPasswordAsync(AccountId id, string password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(password);
        var account = Account(id) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
        var normalized = AppPasswordInput.Normalized(password);
        await _configuration.MakeConnector((_, _, _) => Task.FromResult(account)).VerifyAsync(account.Email, normalized, cancellationToken).ConfigureAwait(false);
        _configuration.Credentials.Save(account.Email, normalized);
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ForgetStatus(id);
            await _coordinator.RemoveAsync(id, cancellationToken: cancellationToken).ConfigureAwait(false);
            await BeginAsync(account, normalized, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ = _lifecycle.Release();
        }

        Hub.Publish([id]);
    }

    // Views

    public IReadOnlyList<AccountView> Views() => _preferences.Views.Views;

    /// <summary>Saves a view of two or more accounts (<see cref="AccountViewException"/> when the name or the members are not valid).</summary>
    public AccountView CreateView(string name, IReadOnlyList<AccountId> accountIds)
    {
        var view = _preferences.Views.Create(name, accountIds, OrderedAccounts().Select(account => account.Id).ToList());
        Hub.Publish(view.AccountIds);
        return view;
    }

    public AccountView UpdateView(AccountViewId id, string name, IReadOnlyList<AccountId> accountIds)
    {
        var old = _preferences.Views.Views.FirstOrDefault(view => view.Id == id);
        var view = _preferences.Views.Update(id, name, accountIds, OrderedAccounts().Select(account => account.Id).ToList());
        Hub.Publish(view.AccountIds.Concat(old?.AccountIds ?? []));
        return view;
    }

    public void DeleteView(AccountViewId id)
    {
        var old = _preferences.Views.Views.FirstOrDefault(view => view.Id == id);
        if (_preferences.Views.Delete(id) && old is not null)
        {
            Hub.Publish(old.AccountIds);
        }
    }
}
