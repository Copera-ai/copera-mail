namespace GNative.Desktop.Shell;

public enum OnboardingStep
{
    Welcome,
    Account,
    Notifications,
    DefaultMail,
    Ready,
}

public static class OnboardingSteps
{
    /// <summary>The name in the list on the left.</summary>
    public static string Title(this OnboardingStep step) => step switch
    {
        OnboardingStep.Welcome => "Welcome",
        OnboardingStep.Account => "Google account",
        OnboardingStep.Notifications => "Notifications",
        OnboardingStep.DefaultMail => "Default mail app",
        OnboardingStep.Ready => "Ready",
        _ => throw new ArgumentOutOfRangeException(nameof(step)),
    };
}

public enum OnboardingProgress
{
    Done,
    Current,
    Upcoming,
}

/// <summary>
/// The first-run flow as a state machine: no views, no system calls (OnboardingFlow.swift). "Waiting for browser…" is a state of the
/// account step. Ported with the shell because the system tests share it; the screens come with the onboarding part.
/// </summary>
public sealed class OnboardingFlow
{
    public OnboardingStep Step { get; private set; } = OnboardingStep.Welcome;

    public bool IsWaitingForBrowser { get; private set; }

    public bool IsFinished { get; private set; }

    public string? AccountEmail { get; private set; }

    public OnboardingProgress ProgressOf(OnboardingStep other)
    {
        if (other < Step || (IsFinished && other == OnboardingStep.Ready))
        {
            return OnboardingProgress.Done;
        }

        return other == Step ? OnboardingProgress.Current : OnboardingProgress.Upcoming;
    }

    /// <summary>Whether the flow opens: on the first run, and whenever there is no account.</summary>
    public static bool ShouldShow(bool completedBefore, int accountCount) => !completedBefore || accountCount == 0;

    /// <summary>"Continue" on the welcome step.</summary>
    public void Start()
    {
        if (Step == OnboardingStep.Welcome)
        {
            Step = OnboardingStep.Account;
        }
    }

    /// <summary>"Add Account": the browser opens and the step waits.</summary>
    public void BeginSignIn()
    {
        if (Step == OnboardingStep.Account)
        {
            IsWaitingForBrowser = true;
        }
    }

    /// <summary>"Cancel" while waiting.</summary>
    public void CancelSignIn() => IsWaitingForBrowser = false;

    /// <summary>The sign-in finished: the account is here and the flow moves on.</summary>
    public void AccountAdded(string email)
    {
        if (Step != OnboardingStep.Account)
        {
            return;
        }

        AccountEmail = email;
        IsWaitingForBrowser = false;
        Step = OnboardingStep.Notifications;
    }

    /// <summary>"Not Now" on the account step leaves the flow without an account; on the next steps it skips that step.</summary>
    public void Skip()
    {
        IsWaitingForBrowser = false;
        switch (Step)
        {
            case OnboardingStep.Welcome:
            case OnboardingStep.Account:
                IsFinished = true;
                break;
            case OnboardingStep.Notifications:
                Step = OnboardingStep.DefaultMail;
                break;
            case OnboardingStep.DefaultMail:
                Step = OnboardingStep.Ready;
                break;
            case OnboardingStep.Ready:
                IsFinished = true;
                break;
            default:
                break;
        }
    }

    /// <summary>The step's main action was done ("Allow Notifications", "Make Default"): on to the next step.</summary>
    public void CompleteStep()
    {
        switch (Step)
        {
            case OnboardingStep.Notifications:
                Step = OnboardingStep.DefaultMail;
                break;
            case OnboardingStep.DefaultMail:
                Step = OnboardingStep.Ready;
                break;
            default:
                break;
        }
    }

    /// <summary>"Open Mailbox".</summary>
    public void Finish()
    {
        if (Step == OnboardingStep.Ready)
        {
            IsFinished = true;
        }
    }
}
