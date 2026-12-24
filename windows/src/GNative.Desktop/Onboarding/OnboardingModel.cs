using GNative.Desktop.Shell;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Onboarding;

/// <summary>What the first-run screens ask of the app (OnboardingModel.swift): sign in, notifications, the default mail app.</summary>
public interface IOnboardingEffects
{
    /// <summary>Opens Google in the browser and waits. Returns the new account's address, or null when the user cancelled.</summary>
    Task<string?> AddAccountAsync();

    void CancelSignIn();

    /// <summary>The Google page being waited on, for "Copy Link" and "Open Again".</summary>
    Uri? SignInLink { get; }

    void OpenLink(Uri address);

    void CopyText(string text);

    /// <summary>Windows asks nothing for notifications: this makes sure they are on and posts nothing. False when they are unavailable.</summary>
    Task<bool> EnableNotificationsAsync();

    /// <summary>Windows does not let an app take the default by itself: this opens Settings, Default apps.</summary>
    void OpenDefaultApps();

    /// <summary>The flow ended: it does not open again on its own while there is an account.</summary>
    void MarkCompleted();
}

/// <summary>
/// The first-run window's state: the step machine of the shell (<see cref="OnboardingFlow"/>) plus what each button does. No XAML types.
/// </summary>
public sealed class OnboardingModel : ObservableObject
{
    private readonly IOnboardingEffects _effects;
    private string _message = string.Empty;

    public OnboardingModel(IOnboardingEffects effects, OnboardingFlow? flow = null)
    {
        ArgumentNullException.ThrowIfNull(effects);
        _effects = effects;
        Flow = flow ?? new OnboardingFlow();
    }

    public OnboardingFlow Flow { get; }

    /// <summary>Raised when the flow ends and the window closes.</summary>
    public event EventHandler? Finished;

    /// <summary>A problem to show under the step ("Sign-in timed out"), or empty.</summary>
    public string Message
    {
        get => _message;
        private set => Set(ref _message, value);
    }

    public string Title => Flow.Step switch
    {
        OnboardingStep.Welcome => "Welcome to gnative",
        OnboardingStep.Account => Flow.IsWaitingForBrowser ? "Waiting for browser\u2026" : "Add Your Google Account",
        OnboardingStep.Notifications => "Stay in the Loop",
        OnboardingStep.DefaultMail => "Make gnative Your Mail App",
        _ => "You're All Set",
    };

    public string Body => Flow.Step switch
    {
        OnboardingStep.Welcome => "A fast, native Gmail client. Your mail stays on this PC and goes only to Google.",
        OnboardingStep.Account => Flow.IsWaitingForBrowser
            ? "Finish signing in with Google in your browser. gnative never sees your password."
            : "You sign in with Google in your browser. Nothing is stored outside this PC.",
        OnboardingStep.Notifications => "Get a notification for each account's new mail, with Archive and Trash right in the banner.",
        OnboardingStep.DefaultMail => "Open mailto links in gnative. Windows asks you to choose the app yourself.",
        _ => Flow.AccountEmail is { } email ? $"{email} is syncing. Your mail will appear in a moment." : "Add an account any time from the rail.",
    };

    public string PrimaryText => Flow.Step switch
    {
        OnboardingStep.Welcome => "Continue",
        OnboardingStep.Account => Flow.IsWaitingForBrowser ? "Open Again" : "Add Account",
        OnboardingStep.Notifications => "Allow Notifications",
        OnboardingStep.DefaultMail => "Make Default",
        _ => "Open Mailbox",
    };

    public string? SecondaryText => Flow.Step switch
    {
        OnboardingStep.Welcome => null,
        OnboardingStep.Account => Flow.IsWaitingForBrowser ? "Cancel" : "Not Now",
        OnboardingStep.Ready => null,
        _ => "Not Now",
    };

    public bool ShowsCopyLink => Flow.Step == OnboardingStep.Account && Flow.IsWaitingForBrowser;

    public async Task PrimaryAsync()
    {
        Message = string.Empty;
        switch (Flow.Step)
        {
            case OnboardingStep.Welcome:
                Flow.Start();
                break;
            case OnboardingStep.Account when Flow.IsWaitingForBrowser:
                if (_effects.SignInLink is { } link)
                {
                    _effects.OpenLink(link);
                }

                break;
            case OnboardingStep.Account:
                Flow.BeginSignIn();
                Changed();
                try
                {
                    if (await _effects.AddAccountAsync().ConfigureAwait(true) is { } email)
                    {
                        Flow.AccountAdded(email);
                    }
                    else
                    {
                        Flow.CancelSignIn();
                    }
                }
                catch (Exception error) when (error is InvalidOperationException or IOException or HttpRequestException or TimeoutException)
                {
                    Flow.CancelSignIn();
                    Message = "Couldn't add the account. Try again.";
                }

                break;
            case OnboardingStep.Notifications:
                _ = await _effects.EnableNotificationsAsync().ConfigureAwait(true);
                Flow.CompleteStep();
                break;
            case OnboardingStep.DefaultMail:
                _effects.OpenDefaultApps();
                Flow.CompleteStep();
                break;
            default:
                Flow.Finish();
                break;
        }

        Changed();
        CompleteIfFinished();
    }

    public void Secondary()
    {
        Message = string.Empty;
        if (Flow is { Step: OnboardingStep.Account, IsWaitingForBrowser: true })
        {
            _effects.CancelSignIn();
            Flow.CancelSignIn();
        }
        else
        {
            Flow.Skip();
        }

        Changed();
        CompleteIfFinished();
    }

    public void CopyLink()
    {
        if (_effects.SignInLink is { } link)
        {
            _effects.CopyText(link.AbsoluteUri);
        }
    }

    private void CompleteIfFinished()
    {
        if (Flow.IsFinished)
        {
            _effects.MarkCompleted();
            Finished?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Changed()
    {
        Raise(nameof(Title));
        Raise(nameof(Body));
        Raise(nameof(PrimaryText));
        Raise(nameof(SecondaryText));
        Raise(nameof(ShowsCopyLink));
        Raise(string.Empty);
    }
}
