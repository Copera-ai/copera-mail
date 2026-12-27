using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Mail;
using GNative.Desktop.Shell;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Tests.Shell;

public class ShellIntegrationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 41, 0, TimeSpan.Zero);

    private sealed class Rig : IDisposable
    {
        public Rig(ShellSettings? settings = null)
        {
            Settings = new DefaultShellSettings();
            Settings.Update(settings ?? new ShellSettings());
            Shell = new ShellIntegration(Host, Settings, Hud, Board, Clock);
        }

        public FakeHost Host { get; } = new();

        public FakeHud Hud { get; } = new();

        public FakeClipboard Board { get; } = new();

        public ManualClock Clock { get; } = new();

        public DefaultShellSettings Settings { get; }

        public ShellIntegration Shell { get; }

        public void Dispose() => Shell.Dispose();
    }

    private static LoginCodeArrival Code(string id = "m1", string code = "482913", AccountId? account = null) =>
        new(account ?? FakeHost.Nodo, "t-" + id, id, "GitHub", new LoginCodeKind.Code(code), Now, "noreply@github.example");

    private static LoginCodeArrival Link() =>
        new(FakeHost.Nodo, "t-l", "ml", "Notion", new LoginCodeKind.Link(new Uri("https://login.notion.example/x")), Now);

    [Fact]
    public void ACodeShowsTheHudWhileTheAppIsInTheBackground()
    {
        using var rig = new Rig();
        rig.Shell.OnLoginCode(Code());
        var (content, position, offset) = Assert.Single(rig.Hud.Shown);
        Assert.Equal(HudKind.Code, content.Kind);
        Assert.Equal("482 913", content.Headline);
        Assert.Equal("GitHub, to Nodo", content.Source);
        Assert.Equal("GN.Tint.Blue", content.TintKey);
        Assert.Equal("Copy Code", content.ButtonText);
        Assert.Equal(CodeHUDPosition.BottomCenter, position);
        Assert.Equal(120, offset);
    }

    [Fact]
    public void AnActiveAppOrTheSettingKeepsTheHudAway()
    {
        using (var active = new Rig())
        {
            active.Host.IsAppActive = true;
            active.Shell.OnLoginCode(Code());
            Assert.Empty(active.Hud.Shown);
            Assert.Single(active.Shell.RecentCodes(Now)); // the tray menu still lists it
        }

        using var off = new Rig(new ShellSettings { ShowLoginCodeHud = false });
        off.Shell.OnLoginCode(Code());
        Assert.Empty(off.Hud.Shown);
    }

    [Fact]
    public void TheHudFollowsThePositionAndOffsetSettings()
    {
        using var rig = new Rig(new ShellSettings { HudPosition = CodeHUDPosition.TopRight, HudOffset = 60 });
        rig.Shell.OnLoginCode(Code());
        Assert.Equal((CodeHUDPosition.TopRight, 60.0), (rig.Hud.Shown[0].Position, rig.Hud.Shown[0].Offset));
    }

    [Fact]
    public void ACodeCanBeCopiedAutomaticallyAndClearedLater()
    {
        using var rig = new Rig(new ShellSettings { CopyLoginCodeAutomatically = true, ClearClipboardAfterCode = true });
        rig.Host.IsAppActive = true;
        rig.Shell.OnLoginCode(Code());
        Assert.Equal("482913", rig.Board.Text);
        rig.Clock.Advance(TimeSpan.FromSeconds(91));
        Assert.Null(rig.Board.Text);
    }

    [Fact]
    public void ALinkIsNeverCopied()
    {
        using var rig = new Rig(new ShellSettings { CopyLoginCodeAutomatically = true });
        rig.Shell.OnLoginCode(Link());
        Assert.Null(rig.Board.Text);
        var content = rig.Hud.Shown.Single().Content;
        Assert.Equal(HudKind.Link, content.Kind);
        Assert.Equal("Sign-in link", content.Headline);
        Assert.Equal("Open Link", content.ButtonText);
        Assert.Equal("login.notion.example", content.Link!.Host);
    }

    [Fact]
    public void TheHudButtonCopiesAndMarksTheThreadRead()
    {
        using var rig = new Rig();
        rig.Shell.OnLoginCode(Code());
        rig.Hud.LastAction!();
        Assert.Equal("482913", rig.Board.Text);
        Assert.Equal(["read acct-nodo/t-m1"], rig.Host.Calls);
        // The card closes after its action.
        Assert.Equal(1, rig.Hud.Hidden);
    }

    [Fact]
    public void TheHudButtonOfALinkOpensIt()
    {
        using var rig = new Rig();
        rig.Shell.OnLoginCode(Link());
        rig.Hud.LastAction!();
        Assert.Equal(["open login.notion.example"], rig.Host.Calls);
        Assert.Null(rig.Board.Text);
    }

    [Fact]
    public void ANoticeIsAPlainCardWithoutAButton()
    {
        using var rig = new Rig();
        rig.Shell.ShowNotice("Settings", "Settings arrive with the preferences phase.");
        var content = rig.Hud.Shown.Single().Content;
        Assert.Equal((HudKind.Notice, "Copera Mail", "Settings"), (content.Kind, content.Source, content.Headline));
        Assert.Null(content.ButtonText);
    }

    [Fact]
    public void OnlyWebLinksAreOpened()
    {
        using var rig = new Rig();
        var hostile = Link() with { Kind = new LoginCodeKind.Link(new Uri("file:///C:/Windows/System32/calc.exe")) };
        rig.Shell.Activate(hostile);
        Assert.Empty(rig.Host.Calls);
    }

    [Fact]
    public void AFocusFilterHidesTheCodesOfOtherAccounts()
    {
        using var rig = new Rig();
        rig.Shell.ApplyFocus(new HashSet<AccountId> { FakeHost.Personal });
        rig.Shell.OnLoginCode(Code());
        Assert.Empty(rig.Hud.Shown);
        Assert.Empty(rig.Shell.RecentCodes(Now));
        rig.Shell.OnLoginCode(Code("m2", "111222", FakeHost.Personal));
        Assert.Single(rig.Hud.Shown);
        rig.Shell.ApplyFocus(null);
        rig.Shell.OnLoginCode(Code("m3"));
        Assert.Equal(2, rig.Hud.Shown.Count);
    }

    [Fact]
    public void SentLateIsAPlainNoticeWithoutAButton()
    {
        using var rig = new Rig();
        rig.Host.IsAppActive = true; // shown even while the app is in front: the user needs to know
        rig.Shell.ShowSentLate(FakeHost.Nodo);
        var content = rig.Hud.Shown.Single().Content;
        Assert.Equal(HudKind.Notice, content.Kind);
        Assert.Equal("Sent late", content.Headline);
        Assert.Equal("Copera Mail, to Nodo", content.Source);
        Assert.Contains("PC was off or asleep", content.Detail, StringComparison.Ordinal);
        Assert.Null(content.ButtonText);
    }

    [Fact]
    public void TheTrayMenuListsTheAccountsAndTheRecentCodes()
    {
        using var rig = new Rig();
        rig.Shell.OnLoginCode(Code());
        var menu = rig.Shell.BuildTrayMenu(Now);
        Assert.Equal("6 Unread Messages", ((TrayTitle)menu[0]).Text);
        Assert.Equal(["Personal", "Nodo"], menu.OfType<TrayAccountRow>().Select(row => row.Name));
        Assert.Single(menu.OfType<TrayCodeRow>());
    }

    [Fact]
    public void TheUnreadTotalFollowsTheFocusFilter()
    {
        using var rig = new Rig();
        Assert.Equal(6, rig.Shell.TotalUnread);
        rig.Shell.ApplyFocus(new HashSet<AccountId> { FakeHost.Nodo });
        Assert.Equal(4, rig.Shell.TotalUnread);
        Assert.Equal(["Nodo"], rig.Shell.BuildTrayMenu(Now).OfType<TrayAccountRow>().Select(row => row.Name));
    }

    [Fact]
    public void TheToolTipAndTheBadgeFollowTheirSettings()
    {
        using var plain = new Rig();
        Assert.Equal("Copera Mail", plain.Shell.TrayToolTip);
        Assert.Equal(6, plain.Shell.TaskbarBadge);

        using var counting = new Rig(new ShellSettings { ShowUnreadInTray = true, ShowTaskbarBadge = false });
        Assert.Equal("Copera Mail: 6 Unread Messages", counting.Shell.TrayToolTip);
        Assert.Equal(0, counting.Shell.TaskbarBadge);
    }

    [Fact]
    public void TrayRowsAct()
    {
        using var rig = new Rig();
        var menu = rig.Shell.BuildTrayMenu(Now);
        rig.Shell.Perform(menu.OfType<TrayAccountRow>().Last());
        foreach (var row in menu.OfType<TrayCommandRow>())
        {
            rig.Shell.Perform(row);
        }

        Assert.Equal(["select acct-nodo", "show", "show", "check", "show", "show", "settings", "quit"], rig.Host.Calls);
        Assert.Equal([new MailtoDraft()], rig.Host.Composed);
    }

    [Fact]
    public void ACodeRowOfTheTrayMenuCopiesIt()
    {
        using var rig = new Rig();
        rig.Host.IsAppActive = true;
        rig.Shell.OnLoginCode(Code());
        rig.Shell.Perform(rig.Shell.BuildTrayMenu(Now).OfType<TrayCodeRow>().Single());
        Assert.Equal("482913", rig.Board.Text);
    }

    [Fact]
    public void TheTrayShowsWithTheSettingsThatNeedIt()
    {
        Assert.True(new ShellSettings().TrayVisible);
        Assert.False(new ShellSettings { ShowTrayIcon = false }.TrayVisible);
        Assert.True(new ShellSettings { ShowTrayIcon = false, HideTaskbarButton = true }.TrayVisible);
        Assert.True(new ShellSettings { ShowTrayIcon = false, ShowUnreadInTray = true }.TrayVisible);
    }

    [Fact]
    public void AMailtoLinkOpensTheComposerFilledInAndBringsTheWindowForward()
    {
        using var rig = new Rig();
        rig.Shell.ComposerReady();
        var draft = MailtoParser.Parse("mailto:a@example.com?subject=Hi")!;
        rig.Shell.OpenMailto(draft);
        Assert.Equal([draft], rig.Host.Composed);
        Assert.Equal(["show"], rig.Host.Calls);
    }

    [Fact]
    public void ALinkThatArrivesBeforeTheComposerIsReadyWaitsForIt()
    {
        using var rig = new Rig();
        var first = MailtoParser.Parse("mailto:a@example.com")!;
        var second = MailtoParser.Parse("mailto:b@example.com")!;
        rig.Shell.OpenMailto(first);
        rig.Shell.OpenMailto(second);
        Assert.Empty(rig.Host.Composed);
        rig.Shell.ComposerReady();
        Assert.Equal([first, second], rig.Host.Composed);
        rig.Shell.ComposerReady();
        Assert.Equal(2, rig.Host.Composed.Count);
    }
}

public class GoToFolderTests
{
    private static MainWindowViewModel Make() =>
        new(new FixtureMailSource(), TimeZoneInfo.Utc, FixtureMailSource.TintOf);

    [Fact]
    public void TheChoicesAreEverySystemMailboxAndEveryLabelOfEveryAccount()
    {
        var model = Make();
        var choices = model.FolderChoices();
        Assert.Equal(
            ["Inbox", "Starred", "Snoozed", "Sent", "Drafts", "All Mail", "Spam", "Trash"],
            choices.Take(8).Select(choice => choice.Title));
        Assert.All(choices.Take(8), choice => Assert.Null(choice.Account));
        Assert.True(choices.Count > 8);
        var labels = choices.Skip(8).ToList();
        Assert.All(labels, choice => Assert.NotNull(choice.Account));
        Assert.All(labels, choice => Assert.Equal(AccountScope.ForAccount(choice.Account!.Id), choice.Scope));
        Assert.Equal(labels.Count, labels.Select(choice => choice.Id).Distinct().Count());
    }

    [Fact]
    public void TheQueryFiltersByTitleIgnoringCase()
    {
        var choices = Make().FolderChoices();
        Assert.Equal(choices.Count, FolderChoice.Matching("  ", choices).Count);
        Assert.Equal(["Trash"], FolderChoice.Matching("tRASH", choices).Where(choice => choice.Account is null).Select(choice => choice.Title));
        Assert.Empty(FolderChoice.Matching("zzzz-nothing", choices));
    }

    [Fact]
    public void TheArrowKeysMoveAndStayInRange()
    {
        var panel = new GoToFolderModel(Make().FolderChoices());
        Assert.Equal("Inbox", panel.HighlightedChoice!.Title);
        panel.MoveUp();
        Assert.Equal(0, panel.Highlighted);
        panel.MoveDown();
        Assert.Equal("Starred", panel.HighlightedChoice!.Title);
        for (var index = 0; index < 500; index++)
        {
            panel.MoveDown();
        }

        Assert.Equal(panel.Results.Count - 1, panel.Highlighted);
        panel.Query = "sent";
        Assert.Equal(0, panel.Highlighted);
        Assert.All(panel.Results, choice => Assert.Contains("sent", choice.Title, StringComparison.OrdinalIgnoreCase));
        panel.Query = "zzzz-nothing";
        Assert.Null(panel.HighlightedChoice);
        panel.MoveDown();
        Assert.Equal(0, panel.Highlighted);
    }

    [Fact]
    public void ASystemMailboxKeepsTheScopeOnScreenAndALabelSwitchesToItsAccount()
    {
        var model = Make();
        model.SelectAccount(FixtureMailSource.Nodo);
        model.GoToFolder(model.FolderChoices().First(choice => choice.Title == "Sent"));
        Assert.Equal(AccountScope.ForAccount(FixtureMailSource.Nodo), model.Navigation.Scope);
        Assert.Equal(MailboxSelection.System(SystemMailbox.Sent), model.Navigation.Mailbox);

        var label = model.FolderChoices().First(choice => choice.Account?.Id == FixtureMailSource.Atelier);
        model.GoToFolder(label);
        Assert.Equal(AccountScope.ForAccount(FixtureMailSource.Atelier), model.Navigation.Scope);
        Assert.Equal(label.Mailbox, model.Navigation.Mailbox);
    }
}

public class NavigationIntentTests
{
    [Fact]
    public void AClickOnANotificationOfAnotherAccountLandsOnThatAccountsThread()
    {
        // NotifyOtherAccountTests.swift step 4: the scope switches to B, the mailbox is its Inbox and its thread is open.
        var model = new MainWindowViewModel(new FixtureMailSource(), TimeZoneInfo.Utc, FixtureMailSource.TintOf);
        model.SelectAccount(FixtureMailSource.Personal);
        var thread = model.Entries.First(entry => entry.Key is { } key && key.Account == FixtureMailSource.Personal);
        Assert.NotNull(thread);
        model.SelectAccount(FixtureMailSource.Nodo);
        var target = model.Entries.First(entry => entry.Key is not null).Key!.Value;
        model.SelectAccount(FixtureMailSource.Personal);

        Assert.True(model.Apply(new NavigationIntent(FixtureMailSource.Nodo, MailboxSelection.Inbox, target.ThreadId)));
        Assert.Equal(AccountScope.ForAccount(FixtureMailSource.Nodo), model.Navigation.Scope);
        Assert.Equal(MailboxSelection.Inbox, model.Navigation.Mailbox);
        Assert.Equal(target, model.Navigation.SelectedThread);
        Assert.Equal(target, model.SelectedThread!.Key);
    }

    [Fact]
    public void AnAccountThatIsGoneChangesNothing()
    {
        var model = new MainWindowViewModel(new FixtureMailSource(), TimeZoneInfo.Utc, FixtureMailSource.TintOf);
        model.SelectAccount(FixtureMailSource.Personal);
        var before = model.Navigation.Scope;
        Assert.False(model.Apply(new NavigationIntent(new AccountId("removed"), MailboxSelection.Inbox, "t")));
        Assert.Equal(before, model.Navigation.Scope);
    }

    [Fact]
    public void AThreadThatIsNotInTheListStillOpensTheAccount()
    {
        var model = new MainWindowViewModel(new FixtureMailSource(), TimeZoneInfo.Utc, FixtureMailSource.TintOf);
        Assert.False(model.Apply(new NavigationIntent(FixtureMailSource.Nodo, MailboxSelection.Inbox, "no-such-thread")));
        Assert.Equal(AccountScope.ForAccount(FixtureMailSource.Nodo), model.Navigation.Scope);
    }

    [Fact]
    public void TheShellReadsTheAccountsAndTheirTintsFromTheViewModel()
    {
        var model = new MainWindowViewModel(new FixtureMailSource(), TimeZoneInfo.Utc, FixtureMailSource.TintOf);
        Assert.Equal(3, model.RailAccounts.Count);
        Assert.Equal("GN.Tint.Tomato", model.TintKeyOf(FixtureMailSource.Personal));
        Assert.Equal("GN.Tint.Blue", model.TintKeyOf(FixtureMailSource.Nodo));
    }
}
