using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Settings;

namespace GNative.Desktop.Tests.Settings;

public class SettingsModelTests
{
    [Fact]
    public void TheMenuListsEveryPanelInOrderAndSearchNarrowsIt()
    {
        var harness = new SettingsHarness();
        var model = harness.Model;
        Assert.Equal(
            ["General", "Appearance", "List & Swipes", "Reading & Privacy", "Writing", "Notifications", "AI", "Shortcuts", "Advanced"],
            model.VisiblePanes.Select(pane => pane.Title()));
        model.Search = "swipe";
        Assert.Equal([AppPane.List], model.VisiblePanes);
        model.Search = "  GMAIL ";
        Assert.Equal([AppPane.Shortcuts], model.VisiblePanes);
        model.Search = "cache";
        Assert.Equal([AppPane.Advanced], model.VisiblePanes);
        model.Search = "nothing like this";
        Assert.Empty(model.VisiblePanes);
        model.Search = string.Empty;
        Assert.Equal(9, model.VisiblePanes.Count);
    }

    [Fact]
    public void SelectingAnAccountShowsItsPagesAndClearsTheSearch()
    {
        var model = new SettingsHarness().Model;
        model.Search = "dark";
        Assert.Equal("Settings", model.MenuTitle);
        Assert.Equal("All accounts", model.MenuSubtitle);
        model.Select(AccountScope.ForAccount(SettingsHarness.Nodo));
        Assert.True(model.ShowsAccountPages);
        Assert.Equal("Nodo", model.MenuTitle);
        Assert.Equal("lia@nodo.example", model.MenuSubtitle);
        Assert.Equal("Account", model.ContentTitle);
        Assert.Equal(string.Empty, model.Search);
        model.AccountPage = AccountPage.Filters;
        Assert.Equal("Filters", model.ContentTitle);
        model.Select(AccountScope.All);
        Assert.False(model.ShowsAccountPages);
        Assert.Equal(model.AppPane.Title(), model.ContentTitle);
    }

    [Fact]
    public void AViewHasNoPageOfItsOwnAndShowsTheAppPanels()
    {
        var model = new SettingsHarness().Model;
        var view = new AccountView(new AccountViewId("v1"), "Work", [SettingsHarness.Personal, SettingsHarness.Nodo]);
        model.Select(AccountScope.ForView(view));
        Assert.True(model.Scope.IsAll);
        Assert.Null(model.SelectedAccount);
    }

    [Fact]
    public void AnAccountThatIsGoneFallsBackToNoSelection()
    {
        var harness = new SettingsHarness();
        harness.Model.Select(AccountScope.ForAccount(SettingsHarness.Nodo));
        harness.Accounts.RemoveAll(account => account.Id == SettingsHarness.Nodo);
        Assert.Null(harness.Model.SelectedAccount);
        Assert.False(harness.Model.ShowsAccountPages);
    }

    [Fact]
    public void ShowOpensOnTheAccountPage()
    {
        var model = new SettingsHarness().Model;
        model.Show(AccountScope.ForAccount(SettingsHarness.Personal), AccountPage.Filters);
        Assert.Equal(SettingsHarness.Personal, model.SelectedAccount?.Id);
        Assert.Equal(AccountPage.Filters, model.AccountPage);
    }

    [Fact]
    public void EditsGoToTheStoreAtOnce()
    {
        var harness = new SettingsHarness();
        harness.Model.Edit(app => app with { Appearance = app.Appearance with { Theme = AppTheme.Dark } });
        harness.Model.EditAccount(SettingsHarness.Nodo, preferences => preferences with { Notify = NotifyScope.All });
        Assert.Equal(AppTheme.Dark, new PreferencesStore(harness.Backend).App.Appearance.Theme);
        Assert.Equal(NotifyScope.All, new PreferencesStore(harness.Backend).Account(SettingsHarness.Nodo).Notify);
    }

    [Fact]
    public async Task RemovingTheSelectedAccountRemovesItsServerSideStateItsPreferencesAndItsColour()
    {
        var harness = new SettingsHarness();
        var model = harness.Model;
        model.Tint(SettingsHarness.Nodo);
        model.EditAccount(SettingsHarness.Nodo, preferences => preferences with { Description = "Work" });
        model.Select(AccountScope.ForAccount(SettingsHarness.Nodo));
        await model.RemoveSelectedAccountAsync(revokeAccess: true);
        Assert.Equal([SettingsHarness.Nodo], harness.Admin.Removed);
        Assert.Equal([true], harness.Admin.RevokedOnRemove);
        Assert.Null(harness.Colors.Tint(SettingsHarness.Nodo));
        Assert.Null(harness.Preferences.Account(SettingsHarness.Nodo).Description);
        Assert.True(model.Scope.IsAll);
    }

    [Fact]
    public async Task RemovingWithoutASelectedAccountDoesNothing()
    {
        var harness = new SettingsHarness();
        await harness.Model.RemoveSelectedAccountAsync();
        Assert.Empty(harness.Admin.Removed);
    }

    [Fact]
    public void FilterCountsAreKeptPerAccount()
    {
        var model = new SettingsHarness().Model;
        Assert.Null(model.FilterCount(SettingsHarness.Personal));
        model.SetFilterCount(SettingsHarness.Personal, 3);
        Assert.Equal(3, model.FilterCount(SettingsHarness.Personal));
        Assert.Null(model.FilterCount(SettingsHarness.Nodo));
    }

    [Fact]
    public void EveryPanelAndEveryValueHasATitle()
    {
        foreach (var pane in Enum.GetValues<AppPane>())
        {
            Assert.False(string.IsNullOrWhiteSpace(pane.Title()));
            Assert.False(string.IsNullOrWhiteSpace(pane.Glyph()));
            Assert.True(pane.Matches(pane.Title()));
        }

        foreach (var theme in Enum.GetValues<AppTheme>())
        {
            Assert.NotEmpty(theme.Title());
        }

        foreach (var swipe in Enum.GetValues<SwipeKind>())
        {
            Assert.True(swipe.Title().Length > 0 && swipe.Glyph().Length == 1);
        }

        Assert.Equal("Off", UndoSendDelay.Disabled.Title());
        Assert.Equal("20 seconds", UndoSendDelay.Seconds20.Title());
        Assert.Equal("Default", ListDensity.Standard.Title());
        Assert.Equal("Inbox only", NotifyScope.Inbox.Title());
        Assert.Equal("Archive (Remove from Inbox)", DeleteKeyAction.ArchiveRemovingFromInbox.Title());
        Assert.Equal("Extra high", AIEffortChoice.Xhigh.Title());
    }
}

public class NotificationRowTests
{
    [Fact]
    public void TheSwitchIsOnUnlessTheAccountIsOff()
    {
        Assert.True(NotificationRows.IsOn(NotifyScope.Inbox));
        Assert.True(NotificationRows.IsOn(NotifyScope.Important));
        Assert.False(NotificationRows.IsOn(NotifyScope.None));
    }

    [Fact]
    public void SwitchingOnRestoresAllMailAndSwitchingOffSetsOff()
    {
        Assert.Equal(NotifyScope.All, NotificationRows.WithSwitch(NotifyScope.None, on: true));
        Assert.Equal(NotifyScope.Important, NotificationRows.WithSwitch(NotifyScope.Important, on: true));
        Assert.Equal(NotifyScope.None, NotificationRows.WithSwitch(NotifyScope.Inbox, on: false));
    }
}

public class ShortcutsPaneModelTests
{
    [Fact]
    public void TheGmailSetLightsItsSingleKeysAndListsMenuAndSingleKeyRows()
    {
        var harness = new SettingsHarness();
        var pane = new ShortcutsPaneModel(harness.Model);
        Assert.Empty(pane.SingleKeys);
        pane.Choose(ShortcutSet.Gmail);
        Assert.Equal(ShortcutSet.Gmail, harness.Preferences.App.Shortcuts.Set);
        Assert.Contains("J", pane.SingleKeys);
        Assert.Contains("/", pane.SingleKeys);
        Assert.DoesNotContain("G", pane.SingleKeys);
        Assert.DoesNotContain(pane.Listed, binding => binding.Command.Kind == ShortcutCommandKind.SwitchAccount);
        Assert.Contains(pane.Listed, binding => binding.Then == "i");
    }

    [Fact]
    public void TheListNamesEveryCommandOfTheMenu()
    {
        var pane = new ShortcutsPaneModel(new SettingsHarness().Model);
        Assert.Equal(19, pane.Listed.Count);
        Assert.Equal("New Message", pane.Listed[0].Command.SettingsTitle);
    }
}

public class UpdateStatusTextTests
{
    // Ported from the update status text suite of UpdateStatusTextTests.swift (the build number is Sparkle's and has no Windows counterpart).
    private static readonly DateTimeOffset Now = new(2027, 1, 15, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2027, 1, 15, 12, 0, 0, DateTimeKind.Unspecified)));

    [Fact]
    public void NeverCheckedSaysSo() =>
        Assert.Equal("Version 0.4.0 · Last checked: never", UpdateStatusText.Make("0.4.0", null, Now));

    [Fact]
    public void TodayAndYesterdayAreNamed()
    {
        Assert.Contains("Last checked: today at", UpdateStatusText.Make("0.4.0", Now.AddMinutes(-60), Now), StringComparison.Ordinal);
        Assert.Contains("Last checked: yesterday at", UpdateStatusText.Make("0.4.0", Now.AddDays(-1), Now), StringComparison.Ordinal);
    }

    [Fact]
    public void OlderChecksShowTheDate()
    {
        var old = UpdateStatusText.Make("0.4.0", Now.AddDays(-5), Now);
        Assert.StartsWith("Version 0.4.0 · Last checked: ", old, StringComparison.Ordinal);
        Assert.DoesNotContain("today", old, StringComparison.Ordinal);
        Assert.DoesNotContain("yesterday", old, StringComparison.Ordinal);
    }
}
