using GNative.Core.Accounts;
using GNative.Desktop.Onboarding;

namespace GNative.Desktop.Tests.Onboarding;

public class OnboardingModelTests
{
    private sealed class Effects : IOnboardingEffects
    {
        public Func<string, string, CancellationToken, Task<string>> Connect { get; set; } = (email, _, _) => Task.FromResult(email);

        public Task<string> ConnectAsync(string email, string password, CancellationToken cancellationToken) => Connect(email, password, cancellationToken);

        public void OpenAppPasswordsPage()
        {
        }

        public Task<bool> EnableNotificationsAsync() => Task.FromResult(true);

        public void OpenDefaultApps()
        {
        }

        public void MarkCompleted()
        {
        }
    }

    private static OnboardingModel Ready(Effects effects)
    {
        var model = new OnboardingModel(effects, OnboardingMode.AddInbox) { Email = "ana@example.test" };
        model.ContinueWithEmail();
        model.Password = "abcd efgh ijkl mnop";
        return model;
    }

    [Fact]
    public void ANineCharacterPasswordShowsTheFormatHintAndCannotConnect()
    {
        var model = Ready(new Effects());
        model.Password = "abcdefghi";
        Assert.True(model.ShowsPasswordFormatHint);
        Assert.False(model.PasswordIsComplete);
    }

    [Fact]
    public void AWholeAppPasswordHidesTheFormatHint()
    {
        var model = Ready(new Effects());
        model.Password = "abcd efgh ijkl mnop";
        Assert.False(model.ShowsPasswordFormatHint);
        Assert.True(model.PasswordIsComplete);
        model.Password = string.Empty;
        Assert.False(model.ShowsPasswordFormatHint);
    }

    [Fact]
    public async Task AConnectedInboxIsListedAndTheFlowStopsWaiting()
    {
        var model = Ready(new Effects());
        await model.ConnectAsync();
        Assert.Equal(InboxEntry.Connected, model.Entry);
        Assert.Equal(["ana@example.test"], model.Accounts);
        Assert.False(model.IsWaiting);
        Assert.Equal(string.Empty, model.Password);
    }

    [Fact]
    public async Task AConnectorFailureShowsItsMessageAndGoesBackToThePassword()
    {
        var model = Ready(new Effects { Connect = (_, _, _) => Task.FromException<string>(new AccountConnectorException(AccountConnectorError.WrongPassword)) });
        await model.ConnectAsync();
        Assert.Equal(InboxEntry.Password, model.Entry);
        Assert.Equal(AccountConnectorMessages.Onboarding(AccountConnectorError.WrongPassword), model.Problem);
        Assert.False(model.IsWaiting);
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(InvalidOperationException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public async Task AnyOtherFailureIsAGenericProblemAndNeverLeavesTheWindowConnecting(Type failure)
    {
        var effects = new Effects { Connect = (_, _, _) => Task.FromException<string>((Exception)Activator.CreateInstance(failure)!) };
        var model = Ready(effects);
        await model.ConnectAsync();
        Assert.Equal(InboxEntry.Password, model.Entry);
        Assert.Equal(AccountConnectorMessages.Onboarding(AccountConnectorError.Other), model.Problem);
        Assert.False(model.IsWaiting);
        Assert.False(model.Flow.IsConnecting);

        // And the user can try again.
        effects.Connect = (email, _, _) => Task.FromResult(email);
        await model.ConnectAsync();
        Assert.Equal(InboxEntry.Connected, model.Entry);
    }

    [Fact]
    public async Task CancellingWhileConnectingLeavesNoProblemAndNoWaiting()
    {
        var started = new TaskCompletionSource();
        var effects = new Effects
        {
            Connect = async (_, _, token) =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, token);
                return string.Empty;
            },
        };
        var model = Ready(effects);
        var attempt = model.ConnectAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        model.CancelConnect();
        await attempt.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(model.Problem);
        Assert.False(model.IsWaiting);
    }
}
