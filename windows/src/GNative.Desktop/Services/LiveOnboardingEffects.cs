using GNative.Core.Accounts;
using GNative.Desktop.Onboarding;

namespace GNative.Desktop.Services;

/// <summary>The first-run buttons over the live services.</summary>
public sealed class LiveOnboardingEffects(
    AppServices services,
    Action<Uri> openLink,
    Func<Task<bool>> enableNotifications,
    Action openDefaultApps) : IOnboardingEffects
{
    /// <summary>Google's page where an app password is created.</summary>
    public static Uri AppPasswordsPage { get; } = new("https://myaccount.google.com/apppasswords");

    public async Task<string> ConnectAsync(string email, string password, CancellationToken cancellationToken)
    {
        var account = await services.CreateConnector().ConnectAsync(email, password, cancellationToken).ConfigureAwait(true);
        return account.Email;
    }

    public void OpenAppPasswordsPage() => openLink(AppPasswordsPage);

    public Task<bool> EnableNotificationsAsync() => enableNotifications();

    public void OpenDefaultApps() => openDefaultApps();

    public void MarkCompleted() => services.Preferences.OnboardingCompleted = true;
}
