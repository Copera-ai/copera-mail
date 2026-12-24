using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Services;
using GNative.Desktop.Tests.Services;

namespace GNative.Desktop.Tests.Services;

/// <summary>Ported from LabelNameRulesTests, TestAccountAllowlistTests, AutoReadControllerTests and the UpdateHub tests (GNAppCore).</summary>
public class ServiceRulesTests
{
    [Theory]
    [InlineData("", LabelNameProblem.Empty)]
    [InlineData("   ", LabelNameProblem.Empty)]
    [InlineData("Inbox", LabelNameProblem.Reserved)]
    [InlineData("/Work", LabelNameProblem.InvalidCharacters)]
    [InlineData("Work/", LabelNameProblem.InvalidCharacters)]
    [InlineData("Existing", LabelNameProblem.AlreadyExists)]
    public void BadLabelNamesAreRefusedWithTheirReason(string raw, LabelNameProblem expected)
    {
        var error = Assert.Throws<LabelNameException>(() => LabelNameRules.Validate(raw, ["existing"]));
        Assert.Equal(expected, error.Problem);
    }

    [Fact]
    public void ALabelNameIsTrimmedAndRenamingToItsOwnNameIsAllowed()
    {
        Assert.Equal("Receipts", LabelNameRules.Validate("  Receipts ", []));
        Assert.Equal("receipts", LabelNameRules.Validate("receipts", ["Receipts"], ignoring: "Receipts"));
        Assert.Throws<LabelNameException>(() => LabelNameRules.Validate(new string('a', 226), []));
    }

    [Fact]
    public void RenamingAParentRenamesItsChildren()
    {
        var labels = new List<(string Id, string Name)> { ("1", "Work"), ("2", "Work/Clients"), ("3", "Other") };
        var plan = LabelNameRules.RenamePlan(labels, "1", "Job");
        Assert.Equal([("1", "Job"), ("2", "Job/Clients")], plan);
        Assert.Throws<LabelNameException>(() => LabelNameRules.RenamePlan(labels, "1", "other"));
        Assert.Equal("Job/Taxes", LabelNameRules.FullName("Taxes", "Job"));
    }

    [Fact]
    public void TheAllowlistReadsOnlyTheAccountsKeyInOneOrManyLines()
    {
        var one = TestAccountAllowlist.Parse("accounts = [\"A@example.test\", \"b@example.test\"] # note\nother = [\"c@example.test\"]");
        Assert.Equal(2, one.Accounts.Count);
        Assert.True(one.Allows(" a@EXAMPLE.test "));
        Assert.False(one.Allows("c@example.test"));
        var many = TestAccountAllowlist.Parse("accounts = [\n  \"d@example.test\",\n  \"e@example.test\",\n]\nx = 1");
        Assert.True(many.Allows("e@example.test"));
        Assert.Null(TestAccountAllowlist.Load(Path.Combine(Path.GetTempPath(), "gnative-missing-" + Guid.NewGuid() + ".toml")));
    }

    [Fact]
    public void TheSignInLinkIsKeptUntilCleared()
    {
        var links = new SignInLinks();
        Assert.Null(links.Last);
        links.Record(new Uri("https://accounts.example.test/auth"));
        Assert.NotNull(links.Last);
        links.Clear();
        Assert.Null(links.Last);
    }

    [Fact]
    public void UpdatesWithinTheIntervalLeaveTogetherAsOneUnion()
    {
        var time = new Microsoft.Extensions.Time.Testing.ManualTimeProviderStub();
        using var hub = new UpdateHub(TimeSpan.FromMilliseconds(80), time);
        var seen = new List<DataSourceUpdate>();
        hub.Delivered += seen.Add;
        var a = new AccountId("a");
        var b = new AccountId("b");
        var c = new AccountId("c");
        hub.Publish([a]);
        Assert.Single(seen);
        hub.Publish([b]);
        hub.Publish([c]);
        Assert.Single(seen);
        time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Equal(2, seen.Count);
        Assert.Equal([b, c], seen[1].ChangedAccounts.OrderBy(account => account.Value));
        hub.Publish([]);
        Assert.Equal(2, seen.Count);
    }

    [Fact]
    public void ThePushTopicDefaultsToTheMacsAndTheEnvironmentOverridesOrSwitchesItOff()
    {
        Assert.Equal("projects/gnative/topics/gmail-push", LiveServices.DefaultPushTopic);
        Assert.Equal(LiveServices.DefaultPushTopic, LiveServices.ResolvePushTopic(new Dictionary<string, string>()));
        Assert.Equal("projects/other/topics/t", LiveServices.ResolvePushTopic(new Dictionary<string, string> { [LiveServices.PushTopicVariable] = " projects/other/topics/t " }));
        Assert.Null(LiveServices.ResolvePushTopic(new Dictionary<string, string> { [LiveServices.PushTopicVariable] = "  " }));
    }

    [Fact]
    public void TheShellFollowsTheGeneralPreferences()
    {
        var app = new AppPreferences { General = new GeneralPreferences { ShowMenuBarItem = true, HideDockIcon = true, ShowDockBadge = false } };
        var shell = ShellPreferencesBridge.Map(app);
        Assert.True(shell.ShowTrayIcon);
        Assert.True(shell.HideTaskbarButton);
        Assert.False(shell.ShowTaskbarBadge);
    }

    [Fact]
    public void AutoReadMarksOnlyUnreadFocusedThreadsAndNeverWhenManual()
    {
        var key = new ThreadKey(new AccountId("a"), "t1");
        var marked = new List<ThreadKey>();
        var unread = true;
        var controller = new AutoReadController(() => key, _ => unread, marked.AddRange) { Policy = MarkReadPolicy.Immediately };
        controller.FocusChanged();
        Assert.Equal([key], marked);
        marked.Clear();
        unread = false;
        controller.FocusChanged();
        Assert.Empty(marked);
        unread = true;
        controller.Policy = MarkReadPolicy.Manually;
        controller.FocusChanged();
        Assert.Empty(marked);
        controller.Policy = MarkReadPolicy.Immediately;
        controller.IsSuppressed = true;
        controller.FocusChanged();
        Assert.Empty(marked);
    }

    [Fact]
    public void AutoReadWaitsForTheDelayAndCancelsWhenFocusMoves()
    {
        var time = new Microsoft.Extensions.Time.Testing.ManualTimeProviderStub();
        var current = new ThreadKey(new AccountId("a"), "t1");
        ThreadKey? focus = current;
        var marked = new List<ThreadKey>();
        var controller = new AutoReadController(() => focus, _ => true, marked.AddRange, time) { Policy = MarkReadPolicy.AfterDelay, Delay = TimeSpan.FromSeconds(3) };
        controller.FocusChanged();
        time.Advance(TimeSpan.FromSeconds(1));
        focus = null;
        controller.FocusChanged();
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.Empty(marked);
        focus = current;
        controller.FocusChanged();
        time.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal([current], marked);
    }
}
