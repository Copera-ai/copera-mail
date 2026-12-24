using GNative.Core.Auth;
using GNative.Core.Mail;
using GNative.Core.Search;
using GNative.Desktop.Mail;
using GNative.Desktop.Services;

namespace GNative.Desktop.ViewModels;

/// <summary>What the list area shows instead of rows (ListStates.swift).</summary>
public enum ListViewState
{
    Rows,
    Loading,
    Empty,
    NoUnread,
    NoResults,
}

/// <summary>The sidebar footer dot: green when synced, amber while working or waiting, red offline or failing.</summary>
public enum FooterDot
{
    Ok,
    Busy,
    Problem,
}

/// <summary>A message at the bottom of the window with an optional button ("Undo", "Retry", "Sign in again").</summary>
public sealed record ToastMessage(Guid Id, string Text, string? ActionText = null, Func<Task>? Action = null, int Seconds = 6);

/// <summary>
/// The live half of the main window: accounts that come and go, the footer, search, paging, the sign-in states, undo and the
/// actions (MainWindowModel+SignIn.swift, +Actions.swift). Everything is on the UI thread; the services answer through
/// <see cref="ILiveMailSource.Changed"/>.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private AppServices? _services;
    private string _search = string.Empty;
    private bool _signingIn;
    private ToastMessage? _toast;
    private UndoToken? _undo;
    private ListViewState _listState = ListViewState.Rows;
    private FooterDot _footerDot = FooterDot.Ok;
    private string _startupProblem = string.Empty;

    private ILiveMailSource? Live => _source as ILiveMailSource;

    /// <summary>True when the data comes from the accounts (not the fixture mailbox).</summary>
    public bool IsLive => Live is not null;

    /// <summary>The services behind a live window (null with fixtures).</summary>
    public AppServices? Services => _services;

    /// <summary>Connects the services: sign-in, remove and the settings seams act through them.</summary>
    public void AttachServices(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <summary>The setup problem to show instead of the mailbox (for example "no OAuth client"); empty when there is none.</summary>
    public string StartupProblem
    {
        get => _startupProblem;
        set
        {
            if (Set(ref _startupProblem, value))
            {
                Raise(nameof(HasStartupProblem));
                Raise(nameof(NoAccounts));
            }
        }
    }

    public bool HasStartupProblem => _startupProblem.Length > 0;

    /// <summary>"No Accounts": live, signed out, and not waiting for Google.</summary>
    public bool NoAccounts => IsLive && _accountList.Count == 0 && !_signingIn;

    public bool ShowsSyncFooter => IsLive;

    public FooterDot FooterDotKind
    {
        get => _footerDot;
        private set => Set(ref _footerDot, value);
    }

    public ListViewState ListState
    {
        get => _listState;
        private set
        {
            if (Set(ref _listState, value))
            {
                Raise(nameof(HasListMessage));
                Raise(nameof(ListStateTitle));
                Raise(nameof(ListStateMessage));
                Raise(nameof(ListStateAction));
            }
        }
    }

    public bool HasListMessage => _listState != ListViewState.Rows;

    public string ListStateTitle => _listState switch
    {
        ListViewState.Loading => "Loading…",
        ListViewState.Empty => $"No messages in {ListTitle}",
        ListViewState.NoUnread => $"No unread messages in {ListTitle}",
        ListViewState.NoResults => "No results",
        _ => string.Empty,
    };

    public string ListStateMessage => _listState switch
    {
        ListViewState.Empty => "Messages that land here will show up automatically.",
        ListViewState.NoUnread => "Turn off Show Unread to see everything in this mailbox.",
        ListViewState.NoResults => "Try a different search, or search all mailboxes.",
        _ => string.Empty,
    };

    /// <summary>The button of the list message ("Show All", "Search All Mail"), or null.</summary>
    public string? ListStateAction => _listState switch
    {
        ListViewState.NoUnread => "Show All",
        ListViewState.NoResults when Live is not null && _searchIn == SearchMailbox.Inbox => "Search All Mail",
        _ => null,
    };

    public void RunListStateAction()
    {
        switch (_listState)
        {
            case ListViewState.NoUnread:
                SetFilter(ListFilter.All);
                break;
            case ListViewState.NoResults:
                _searchIn = SearchMailbox.AllMail;
                Refresh();
                break;
            default:
                break;
        }
    }

    private SearchMailbox _searchIn = SearchMailbox.AllMail;

    /// <summary>The list is waiting for the store's first answer: a conversation that is not in the rows yet must not be forgotten.</summary>
    private bool IsListLoading => Live is { } live && live.IsLoading(CurrentQuery());

    private ThreadQuery CurrentQuery() => new(Navigation.Scope, Navigation.Mailbox, _filter, _sort)
    {
        Search = _search,
        SearchIn = _searchIn,
    };

    private void UpdateListState()
    {
        if (Live is not { } live)
        {
            ListState = ListViewState.Rows;
            return;
        }

        var query = CurrentQuery();
        ListState = _rows.Count > 0 ? ListViewState.Rows
            : live.IsLoading(query) ? ListViewState.Loading
            : query.IsSearch ? ListViewState.NoResults
            : _filter == ListFilter.Unread ? ListViewState.NoUnread
            : ListViewState.Empty;
        Raise(nameof(NoAccounts));
    }

    // Footer

    private string _syncText = "Synced just now";

    /// <summary>The sidebar footer: what the sync is doing (fixtures always say it is synced).</summary>
    public string SyncText
    {
        get => _syncText;
        private set => Set(ref _syncText, value);
    }

    private static string FooterFor(int rows) => rows == 0 ? string.Empty : $"Showing {rows} threads";

    private void UpdateSyncFooter()
    {
        if (Live is not { } live)
        {
            return;
        }

        var status = live.Footer;
        FooterDotKind = status.Kind switch
        {
            SyncStatusKind.Synced => FooterDot.Ok,
            SyncStatusKind.Syncing or SyncStatusKind.Waiting => FooterDot.Busy,
            _ => FooterDot.Problem,
        };
        SyncText = FooterTextOf(status, live.Now, _zone);
    }

    /// <summary>The words of the footer: what the Mac says, with the clock of this computer.</summary>
    public static string FooterTextOf(SyncStatus status, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(zone);
        return status.Kind switch
        {
            SyncStatusKind.Syncing when status.Total > 0 => $"Syncing {status.Done} of {status.Total}",
            SyncStatusKind.Syncing => "Syncing…",
            SyncStatusKind.Waiting => "Waiting for Gmail…",
            SyncStatusKind.Offline => status.At is { } last ? $"Offline, last synced {Ago(last, now, zone)}" : "Offline",
            SyncStatusKind.Failed => status.Message.Length == 0 ? "Sync problem" : status.Message,
            _ => $"Synced {Ago(status.At ?? now, now, zone)}",
        };
    }

    private static string Ago(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var elapsed = now - at;
        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return "just now";
        }

        if (elapsed < TimeSpan.FromHours(1))
        {
            return $"{(int)elapsed.TotalMinutes} min ago";
        }

        var local = TimeZoneInfo.ConvertTime(at, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        return local.Date == today ? $"at {local:t}" : local.Date == today.AddDays(-1) ? $"yesterday at {local:t}" : $"on {local:d}";
    }

    private void HookLiveSource()
    {
        if (Live is not { } live)
        {
            return;
        }

        live.Changed += (_, _) => Refresh();
        Raise(nameof(IsLive));
        Raise(nameof(NoAccounts));
        Raise(nameof(ShowsSyncFooter));
    }

    // Search

    public string Search => _search;

    public bool IsSearching => _search.Trim().Length > 0;

    /// <summary>Sets the text of the search box (the view debounces typing). The empty text returns to the mailbox.</summary>
    public void SetSearch(string text)
    {
        text ??= string.Empty;
        if (text == _search)
        {
            return;
        }

        _search = text;
        _searchIn = SearchMailbox.AllMail;
        Raise(nameof(Search));
        Raise(nameof(IsSearching));
        Rebuild();
    }

    /// <summary>A search belongs to the list it was typed in: another mailbox or account starts without it.</summary>
    private void ClearSearchForNavigation()
    {
        if (_search.Length == 0)
        {
            return;
        }

        _search = string.Empty;
        _searchIn = SearchMailbox.AllMail;
        Raise(nameof(Search));
        Raise(nameof(IsSearching));
    }

    // Paging

    /// <summary>The list reached its end: asks for another page when there may be one.</summary>
    public void LoadMore()
    {
        if (Live is { } live && !IsSearching && live.HasMore(CurrentQuery()))
        {
            live.LoadMore(CurrentQuery());
        }
    }

    public void NoteListActivity() => Live?.NoteListActivity();

    /// <summary>"Check mail" / "Synchronize": a cycle on every account.</summary>
    public void CheckMail()
    {
        if (Live is { } live)
        {
            live.SyncNow();
        }
        else
        {
            Refresh();
        }
    }

    // Sign-in

    public bool IsSigningIn
    {
        get => _signingIn;
        private set
        {
            if (Set(ref _signingIn, value))
            {
                Raise(nameof(NoAccounts));
            }
        }
    }

    /// <summary>The Google page of the pending sign-in, for "Open the page again".</summary>
    public Uri? SignInLink => _services?.SignInLinks.Last;

    public ToastMessage? Toast
    {
        get => _toast;
        private set => Set(ref _toast, value);
    }

    public void DismissToast(Guid id)
    {
        if (_toast?.Id == id)
        {
            Toast = null;
        }
    }

    public void ShowToast(string text, string? actionText = null, Func<Task>? action = null, int seconds = 6) =>
        Toast = new ToastMessage(Guid.NewGuid(), text, actionText, action, Math.Max(1, seconds));

    /// <summary>"Add Account": opens Google in the browser and waits. Cancel ends it without a message.</summary>
    public async Task AddAccountAsync()
    {
        if (_services is not { } services || IsSigningIn)
        {
            return;
        }

        IsSigningIn = true;
        try
        {
            var account = await services.AddAccountAsync().ConfigureAwait(true);
            Refresh();
            SelectAccount(account.Id);
            ShowToast($"{account.Email} added.");
        }
        catch (Exception error) when (error is OperationCanceledException || (error is AuthException auth && auth.Kind == AuthErrorKind.Cancelled))
        {
            // The user cancelled: back to where they were.
        }
        catch (AuthException timeout) when (timeout.Kind == AuthErrorKind.TimedOut)
        {
            ShowToast("Sign-in timed out. Try again.", "Retry", AddAccountAsync);
        }
        catch (AuthException)
        {
            ShowToast("Couldn't add the account.", "Retry", AddAccountAsync);
        }
        finally
        {
            IsSigningIn = false;
        }
    }

    public void CancelSignIn() => _services?.CancelSignIn();

    /// <summary>"Sign in again" on an account whose login expired.</summary>
    public async Task ReauthenticateAsync(AccountId account)
    {
        if (_services is not { } services || IsSigningIn)
        {
            return;
        }

        IsSigningIn = true;
        try
        {
            await services.ReauthenticateAsync(account).ConfigureAwait(true);
            Refresh();
            ShowToast("Account reconnected.");
        }
        catch (Exception error) when (error is OperationCanceledException || (error is AuthException auth && auth.Kind == AuthErrorKind.Cancelled))
        {
            // Cancelled.
        }
        catch (AuthException)
        {
            ShowToast("Couldn't reconnect the account.", "Retry", () => ReauthenticateAsync(account));
        }
        catch (AppServicesException)
        {
            ShowToast("That is a different account. Sign in with the same address.");
        }
        finally
        {
            IsSigningIn = false;
        }
    }

    /// <summary>The account needs a new sign-in (its card says "Sign in again").</summary>
    public bool NeedsSignIn(AccountId account) => _accountList.FirstOrDefault(item => item.Id == account)?.Connection == AccountConnection.SignInExpired;

    /// <summary>Removes the account on this computer; with <paramref name="revokeAccess"/> also at Google. Never touches the other devices otherwise.</summary>
    public async Task RemoveAccountAsync(AccountId account, bool revokeAccess)
    {
        if (_services is not { } services)
        {
            RemoveAccount(account);
            return;
        }

        await services.RemoveAccountAsync(account, revokeAccess).ConfigureAwait(true);
        RemoveAccount(account);
    }

    // Actions

    /// <summary>The conversation the actions act on: the open one.</summary>
    private IReadOnlyList<ThreadKey> Targets() => Navigation.SelectedThread is { } key ? [key] : [];

    public bool CanAct => Live is not null && Navigation.SelectedThread is not null;

    /// <summary>Runs an action on the open conversation and offers Undo.</summary>
    public async Task ActAsync(ThreadAction action) => await ActAsync(action, Targets()).ConfigureAwait(true);

    public async Task ActAsync(ThreadAction action, IReadOnlyList<ThreadKey> keys)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (Live is not { } live || keys.Count == 0)
        {
            return;
        }

        var token = await live.PerformAsync(action, keys).ConfigureAwait(true);
        OfferUndo(token);
    }

    public async Task SetLabelAsync(string labelId, bool applied)
    {
        if (Live is { } live && Targets() is { Count: > 0 } keys)
        {
            OfferUndo(await live.SetLabelAsync(labelId, applied, keys).ConfigureAwait(true));
        }
    }

    public async Task MoveToAsync(string labelId)
    {
        if (Live is { } live && Targets() is { Count: > 0 } keys)
        {
            OfferUndo(await live.MoveAsync(keys, labelId).ConfigureAwait(true));
        }
    }

    private void OfferUndo(UndoToken? token)
    {
        _undo = token;
        if (token is { Message.Length: > 0 })
        {
            ShowToast(token.Message, "Undo", UndoAsync);
        }
    }

    /// <summary>Ctrl+Z and the toast's button.</summary>
    public async Task UndoAsync()
    {
        if (_undo is not { } token || Live is not { } live)
        {
            return;
        }

        _undo = null;
        Toast = null;
        await live.UndoAsync(token).ConfigureAwait(true);
    }

    /// <summary>The user labels the sheets list for one account, with their ids.</summary>
    public IReadOnlyList<SidebarLabel> LabelsOf(AccountId account) => _source.Labels(account);

    /// <summary>"Mark all as read" in the open mailbox.</summary>
    public void MarkOpenMailboxRead() => _source.MarkInboxRead(Navigation.Scope.IsAll ? Navigation.AccountIds : Navigation.Scope.Account is { } one ? [one] : [.. Navigation.Scope.Members]);
}
