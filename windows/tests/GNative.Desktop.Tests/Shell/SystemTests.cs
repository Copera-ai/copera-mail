using GNative.Core.Mail;
using GNative.Desktop.Shell;

namespace GNative.Desktop.Tests.Shell;

/// <summary>Ported from FocusFilterTests in SystemExtrasTests.swift.</summary>
public class FocusFilterTests
{
    private static readonly AccountId Work = new("work");
    private static readonly AccountId Home = new("home");

    [Fact]
    public void NoFilterShowsEveryAccountAndAFilterOnlyTheChosenOnes()
    {
        Assert.True(new FocusFilterState().IsVisible(Home));
        var filtered = new FocusFilterState { VisibleAccounts = new HashSet<AccountId> { Work } };
        Assert.True(filtered.IsVisible(Work));
        Assert.False(filtered.IsVisible(Home));
        Assert.Equal([Work], filtered.Filter([Home, Work]));
        Assert.True(filtered.AllowsNotifications(Work));
        Assert.False(filtered.AllowsNotifications(Home));
    }

    [Fact]
    public void ThePrefillHandsADraftOverOnceAndOnlyToItsAccount()
    {
        var prefill = new FilterPrefill<string>();
        Assert.Equal(0, prefill.Revision);
        prefill.Set("from:news.example", Work);
        Assert.Equal(1, prefill.Revision);
        Assert.Null(prefill.Take(Home));
        Assert.Equal("from:news.example", prefill.Take(Work));
        Assert.Null(prefill.Take(Work));
    }
}

/// <summary>Ported from OnboardingFlowTests in SystemExtrasTests.swift.</summary>
public class OnboardingFlowTests
{
    [Fact]
    public void TheStepsRunInTheDesignedOrder()
    {
        Assert.Equal(
            ["Welcome", "Google account", "Notifications", "Default mail app", "Ready"],
            Enum.GetValues<OnboardingStep>().Select(OnboardingSteps.Title));
        var flow = new OnboardingFlow();
        Assert.Equal(OnboardingStep.Welcome, flow.Step);
        flow.Start();
        Assert.Equal(OnboardingStep.Account, flow.Step);
        flow.BeginSignIn();
        Assert.True(flow.IsWaitingForBrowser);
        Assert.Equal(OnboardingStep.Account, flow.Step);
        flow.AccountAdded("lia@example.com");
        Assert.Equal(OnboardingStep.Notifications, flow.Step);
        Assert.False(flow.IsWaitingForBrowser);
        Assert.Equal("lia@example.com", flow.AccountEmail);
        flow.CompleteStep();
        Assert.Equal(OnboardingStep.DefaultMail, flow.Step);
        flow.CompleteStep();
        Assert.Equal(OnboardingStep.Ready, flow.Step);
        flow.Finish();
        Assert.True(flow.IsFinished);
    }

    [Fact]
    public void CancellingTheBrowserStaysOnTheAccountStep()
    {
        var flow = new OnboardingFlow();
        flow.Start();
        flow.BeginSignIn();
        flow.CancelSignIn();
        Assert.Equal(OnboardingStep.Account, flow.Step);
        Assert.False(flow.IsWaitingForBrowser);
        Assert.False(flow.IsFinished);
    }

    [Fact]
    public void NotNowSkipsTheStepsAfterTheAccountAndLeavesBeforeIt()
    {
        var flow = new OnboardingFlow();
        flow.Start();
        var without = new OnboardingFlow();
        without.Start();
        without.Skip();
        Assert.True(without.IsFinished);
        flow.AccountAdded("lia@example.com");
        flow.Skip();
        Assert.Equal(OnboardingStep.DefaultMail, flow.Step);
        flow.Skip();
        Assert.Equal(OnboardingStep.Ready, flow.Step);
        Assert.False(flow.IsFinished);
    }

    [Fact]
    public void TheListMarksDoneCurrentAndUpcoming()
    {
        var flow = new OnboardingFlow();
        flow.Start();
        flow.AccountAdded("lia@example.com");
        Assert.Equal(
            [OnboardingProgress.Done, OnboardingProgress.Done, OnboardingProgress.Current, OnboardingProgress.Upcoming, OnboardingProgress.Upcoming],
            Enum.GetValues<OnboardingStep>().Select(flow.ProgressOf));
    }

    [Fact]
    public void ItOpensOnTheFirstRunAndWhenThereIsNoAccount()
    {
        Assert.True(OnboardingFlow.ShouldShow(completedBefore: false, accountCount: 2));
        Assert.True(OnboardingFlow.ShouldShow(completedBefore: true, accountCount: 0));
        Assert.False(OnboardingFlow.ShouldShow(completedBefore: true, accountCount: 1));
    }

    [Fact]
    public void StepsOutOfOrderAreIgnored()
    {
        var flow = new OnboardingFlow();
        flow.AccountAdded("lia@example.com");
        flow.Finish();
        flow.CompleteStep();
        Assert.Equal(OnboardingStep.Welcome, flow.Step);
        Assert.False(flow.IsFinished);
    }
}

public class CodeClipboardTests
{
    [Fact]
    public void ACodeIsKeptUnlessTheClearingIsOn()
    {
        var clock = new ManualClock();
        var board = new FakeClipboard();
        using var codes = new CodeClipboard(board, clock);
        codes.Copy("482913", clearAfter: false);
        Assert.Equal("482913", board.Text);
        Assert.Equal(0, clock.PendingTimers);
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal("482913", board.Text);
    }

    [Fact]
    public void ItIsClearedNinetySecondsLater()
    {
        var clock = new ManualClock();
        var board = new FakeClipboard();
        using var codes = new CodeClipboard(board, clock);
        codes.Copy("482913", clearAfter: true);
        clock.Advance(TimeSpan.FromSeconds(89));
        Assert.Equal("482913", board.Text);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(board.Text);
        Assert.Equal(1, board.Cleared);
    }

    [Fact]
    public void SomethingElseCopiedInTheMeantimeIsLeftAlone()
    {
        var clock = new ManualClock();
        var board = new FakeClipboard();
        using var codes = new CodeClipboard(board, clock);
        codes.Copy("482913", clearAfter: true);
        board.CopyElsewhere("my notes");
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal("my notes", board.Text);
        Assert.Equal(0, board.Cleared);
    }

    [Fact]
    public void ANewCodeRestartsTheCountdown()
    {
        var clock = new ManualClock();
        var board = new FakeClipboard();
        using var codes = new CodeClipboard(board, clock);
        codes.Copy("111111", clearAfter: true);
        clock.Advance(TimeSpan.FromSeconds(60));
        codes.Copy("222222", clearAfter: true);
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal("222222", board.Text);
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Null(board.Text);
    }
}
