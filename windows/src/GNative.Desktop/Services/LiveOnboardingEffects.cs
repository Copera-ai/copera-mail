using GNative.Core.Auth;
using GNative.Desktop.Onboarding;

namespace GNative.Desktop.Services;

/// <summary>The first-run buttons over the live services.</summary>
public sealed class LiveOnboardingEffects(
    AppServices services,
    Action<Uri> openLink,
    Action<string> copyText,
    Func<Task<bool>> enableNotifications,
    Action openDefaultApps) : IOnboardingEffects
{
    public Uri? SignInLink => services.SignInLinks.Last;

    public async Task<string?> AddAccountAsync()
    {
        try
        {
            return (await services.AddAccountAsync().ConfigureAwait(true)).Email;
        }
        catch (Exception error) when (error is OperationCanceledException || (error is AuthException auth && auth.Kind == AuthErrorKind.Cancelled))
        {
            return null;
        }
        catch (AuthException error)
        {
            throw new InvalidOperationException("The sign-in did not finish.", error);
        }
    }

    public void CancelSignIn() => services.CancelSignIn();

    public void OpenLink(Uri address) => openLink(address);

    public void CopyText(string text) => copyText(text);

    public Task<bool> EnableNotificationsAsync() => enableNotifications();

    public void OpenDefaultApps() => openDefaultApps();

    public void MarkCompleted() => services.Preferences.OnboardingCompleted = true;
}
