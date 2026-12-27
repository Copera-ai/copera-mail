using GNative.Core.Accounts;
using GNative.Desktop.Shell;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Onboarding;

/// <summary>What the first-run screens ask of the app (OnboardingModel.swift): connect an inbox, notifications, the default mail app.</summary>
public interface IOnboardingEffects
{
    /// <summary>
    /// Verifies the app password and adds the account; returns its address. Throws <see cref="AccountConnectorException"/>, or
    /// <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    Task<string> ConnectAsync(string email, string password, CancellationToken cancellationToken);

    /// <summary>Opens Google's App passwords page in the browser.</summary>
    void OpenAppPasswordsPage();

    /// <summary>Windows asks nothing for notifications: this makes sure they are on and posts nothing. False when they are unavailable.</summary>
    Task<bool> EnableNotificationsAsync();

    /// <summary>Windows does not let an app take the default by itself: this opens Settings, Default apps.</summary>
    void OpenDefaultApps();

    /// <summary>The flow ended: it does not open again on its own while there is an account.</summary>
    void MarkCompleted();
}

/// <summary>The pieces of the "Add your inboxes" step.</summary>
public enum InboxEntry
{
    Email,
    Password,
    Connecting,
    Connected,
}

/// <summary>What the window is for: the whole first-run flow, or only the inbox step (the rail's +, the menu, the No Accounts screen).</summary>
public enum OnboardingMode
{
    FirstRun,
    AddInbox,
}

/// <summary>The words for each reason a connection can fail.</summary>
public static class AccountConnectorMessages
{
    public static string Onboarding(AccountConnectorError error) => error switch
    {
        AccountConnectorError.WrongPassword =>
            "Google didn't accept this app password. Check that you pasted the app password, not your Google password, or create a new one.",
        AccountConnectorError.ImapDisabled =>
            "IMAP is turned off for this account, or your Workspace admin doesn't allow it. Ask your admin to turn IMAP on, then try again.",
        AccountConnectorError.Network => "Couldn't reach Google. Check your connection and try again.",
        AccountConnectorError.NotReady => "The password works, but Copera Mail couldn't add the account. Try again in a moment.",
        _ => "Something went wrong while connecting. Try again.",
    };
}

/// <summary>
/// The first-run window's state: the step machine of the shell (<see cref="OnboardingFlow"/>) plus what each button does. No XAML types.
/// The model is used from the UI thread.
/// </summary>
public sealed class OnboardingModel : ObservableObject
{
    private readonly IOnboardingEffects _effects;
    private readonly List<string> _accounts = [];
    private CancellationTokenSource? _connection;
    private InboxEntry _entry = InboxEntry.Email;
    private string? _problem;
    private bool? _notificationsAllowed;
    private string _email = string.Empty;
    private string _password = string.Empty;
    private bool _notified;

    public OnboardingModel(IOnboardingEffects effects, OnboardingMode mode = OnboardingMode.FirstRun, OnboardingFlow? flow = null)
    {
        ArgumentNullException.ThrowIfNull(effects);
        _effects = effects;
        Mode = mode;
        Flow = flow ?? new OnboardingFlow();
        if (mode == OnboardingMode.AddInbox)
        {
            Flow.Start();
        }
    }

    public OnboardingMode Mode { get; }

    public OnboardingFlow Flow { get; }

    public OnboardingStep Step => Flow.Step;

    public bool IsWaiting => Flow.IsConnecting;

    public InboxEntry Entry
    {
        get => _entry;
        private set => Set(ref _entry, value);
    }

    /// <summary>Every inbox connected in this session, in order.</summary>
    public IReadOnlyList<string> Accounts => _accounts;

    public string? Account => _accounts.Count == 0 ? null : _accounts[^1];

    /// <summary>A problem to show under the step, or null.</summary>
    public string? Problem
    {
        get => _problem;
        private set => Set(ref _problem, value);
    }

    public bool? NotificationsAllowed
    {
        get => _notificationsAllowed;
        private set => Set(ref _notificationsAllowed, value);
    }

    public string Email
    {
        get => _email;
        set => Set(ref _email, value);
    }

    public string Password
    {
        get => _password;
        set => Set(ref _password, value);
    }

    public bool EmailIsValid => AppPasswordInput.IsPlausibleEmail(Email);

    public bool IsWorkspace => AppPasswordInput.IsWorkspace(Email);

    public bool PasswordIsComplete => AppPasswordInput.IsComplete(Password);

    /// <summary>The hint under the field: shown while something is typed and it is not yet a whole app password.</summary>
    public const string PasswordFormatHint = "An app password is 16 letters, like abcd efgh ijkl mnop. Your regular Google password won't work.";

    public bool ShowsPasswordFormatHint => Password.Length > 0 && !PasswordIsComplete;

    /// <summary>Raised once, when the flow ends (any way out); the argument says whether an inbox was added.</summary>
    public event Action<bool>? Finished;

    public OnboardingProgress ProgressOf(OnboardingStep step) => Flow.ProgressOf(step);

    public void Start()
    {
        Flow.Start();
        Changed();
    }

    // Inboxes

    /// <summary>"Continue" on the address.</summary>
    public void ContinueWithEmail()
    {
        if (Entry != InboxEntry.Email || !EmailIsValid)
        {
            return;
        }

        Problem = null;
        Entry = InboxEntry.Password;
    }

    /// <summary>"Back" from the password to the address.</summary>
    public void BackToEmail()
    {
        if (Entry != InboxEntry.Password)
        {
            return;
        }

        Problem = null;
        Entry = InboxEntry.Email;
    }

    public void OpenAppPasswordsPage() => _effects.OpenAppPasswordsPage();

    /// <summary>"Connect": verifies the app password and adds the account. Completes when the attempt is over.</summary>
    public async Task ConnectAsync()
    {
        if (Entry != InboxEntry.Password || !PasswordIsComplete || Flow.IsConnecting)
        {
            return;
        }

        Problem = null;
        Entry = InboxEntry.Connecting;
        Flow.BeginConnecting();
        var address = AppPasswordInput.NormalizedEmail(Email);
        var secret = AppPasswordInput.Normalized(Password);
        _connection?.Cancel();
        _connection?.Dispose();
        var source = new CancellationTokenSource();
        _connection = source;
        try
        {
            var added = await _effects.ConnectAsync(address, secret, source.Token).ConfigureAwait(true);
            if (source.IsCancellationRequested || Entry != InboxEntry.Connecting)
            {
                return;
            }

            _ = _accounts.RemoveAll(existing => string.Equals(existing, added, StringComparison.Ordinal));
            _accounts.Add(added);
            Password = string.Empty;
            Entry = InboxEntry.Connected;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (AccountConnectorException error)
        {
            if (source.IsCancellationRequested || Entry != InboxEntry.Connecting)
            {
                return;
            }

            Problem = AccountConnectorMessages.Onboarding(error.Error);
            Entry = InboxEntry.Password;
        }
#pragma warning disable CA1031 // The window must never stay on "Connecting": whatever else the effects throw (storage, sync start) is shown as a generic problem.
        catch (Exception)
#pragma warning restore CA1031
        {
            if (source.IsCancellationRequested || Entry != InboxEntry.Connecting)
            {
                return;
            }

            Problem = AccountConnectorMessages.Onboarding(AccountConnectorError.Other);
            Entry = InboxEntry.Password;
        }
        finally
        {
            Flow.CancelConnecting();
            Changed();
        }
    }

    /// <summary>"Cancel" while connecting.</summary>
    public void CancelConnect()
    {
        _connection?.Cancel();
        Flow.CancelConnecting();
        if (Entry == InboxEntry.Connecting)
        {
            Entry = InboxEntry.Password;
        }

        Changed();
    }

    /// <summary>"Add another inbox" after a connection.</summary>
    public void AddAnother()
    {
        if (Entry != InboxEntry.Connected)
        {
            return;
        }

        Email = string.Empty;
        Password = string.Empty;
        Problem = null;
        Entry = InboxEntry.Email;
    }

    /// <summary>"Continue" after a connection: on to the next step.</summary>
    public void FinishInboxes()
    {
        if (Entry != InboxEntry.Connected || Account is not { } account)
        {
            return;
        }

        if (Mode == OnboardingMode.AddInbox)
        {
            // Nothing follows the inbox step here: the window closes and the new accounts are already syncing.
            Flow.Skip();
            FinishIfNeeded();
            return;
        }

        Flow.AccountAdded(account);
        Changed();
    }

    // Other steps

    public async Task AllowNotificationsAsync()
    {
        NotificationsAllowed = await _effects.EnableNotificationsAsync().ConfigureAwait(true);
        Flow.CompleteStep();
        Changed();
    }

    public void MakeDefault()
    {
        _effects.OpenDefaultApps();
        Flow.CompleteStep();
        Changed();
    }

    /// <summary>"Not Now" on any step.</summary>
    public void Skip()
    {
        _connection?.Cancel();
        Flow.Skip();
        FinishIfNeeded();
        Changed();
    }

    public void OpenMailbox()
    {
        Flow.Finish();
        FinishIfNeeded();
        Changed();
    }

    /// <summary>The window was closed: the flow is over.</summary>
    public void WindowClosed()
    {
        _connection?.Cancel();
        if (Flow.IsFinished)
        {
            return;
        }

        Flow.Skip();
        if (!Flow.IsFinished)
        {
            Flow.Finish();
        }

        FinishIfNeeded();
    }

    private void FinishIfNeeded()
    {
        if (!Flow.IsFinished || _notified)
        {
            return;
        }

        _notified = true;
        _effects.MarkCompleted();
        Finished?.Invoke(_accounts.Count > 0);
    }

    private void Changed()
    {
        Raise(nameof(Step));
        Raise(nameof(IsWaiting));
        Raise(nameof(Account));
        Raise(nameof(EmailIsValid));
        Raise(nameof(IsWorkspace));
        Raise(nameof(PasswordIsComplete));
        Raise(nameof(ShowsPasswordFormatHint));
        Raise(string.Empty);
    }
}
