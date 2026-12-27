using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Preferences;
using GNative.Desktop.Mail;
using GNative.Desktop.Settings;

namespace GNative.Desktop.Tests.Settings;

public class AdvancedPaneModelTests
{
    [Fact]
    public async Task TheCacheBarSplitsTheTotalByAccountInRailOrder()
    {
        var harness = new SettingsHarness();
        var pane = new AdvancedPaneModel(harness.Model);
        await pane.LoadAsync();
        Assert.Equal(["Personal", "Nodo", "Atelier"], pane.Slices.Select(slice => slice.Account.Name));
        Assert.Equal(0.5, pane.Slices[0].Share, 3);
        Assert.Equal("1.8 GB", pane.TotalText);
        Assert.Equal(harness.Model.Tint(SettingsHarness.Nodo), pane.Slices[1].Tint);
    }

    [Fact]
    public async Task ResettingTheFavoritesRestoresTheStandardListAndTellsTheAccounts()
    {
        var harness = new SettingsHarness();
        harness.Model.Edit(app => app with { List = app.List with { Favorites = [FavoriteMailbox.Inbox] } });
        var pane = new AdvancedPaneModel(harness.Model);
        pane.Confirm = Maintenance.ResetFavorites;
        Assert.Equal("Reset favorites?", pane.ConfirmTitle);
        await pane.PerformResetAsync();
        Assert.Null(pane.Confirm);
        Assert.Equal(FavoriteMailbox.Factory, harness.Preferences.App.List.Favorites);
        Assert.Equal(["resetFavorites"], harness.Admin.Log);
    }

    [Fact]
    public async Task ResettingTheCacheCountsAgain()
    {
        var harness = new SettingsHarness();
        var pane = new AdvancedPaneModel(harness.Model);
        pane.Confirm = Maintenance.ResetCache;
        Assert.Equal("Reset Cache", pane.ConfirmButton);
        Assert.Contains("Nothing is deleted from Google", pane.ConfirmMessage, StringComparison.Ordinal);
        await pane.PerformResetAsync();
        Assert.Equal(["resetCache"], harness.Admin.Log);
        Assert.Equal(3, pane.Slices.Count);
    }

    [Fact]
    public async Task TroubleshootingButtonsRunAndSayWhatTheyDid()
    {
        var harness = new SettingsHarness();
        var pane = new AdvancedPaneModel(harness.Model);
        Assert.Null(pane.Done);
        await pane.RetryFailedActionsAsync();
        Assert.Equal("Retrying failed actions.", pane.Done);
        await pane.TestPushAsync();
        Assert.Equal("Test notification requested.", pane.Done);
        Assert.Equal(["retryFailedActions", "testPush"], harness.Admin.Log);
    }

    [Fact]
    public void WithoutAnUpdateServiceThereIsNoUpdateRow()
    {
        var pane = new AdvancedPaneModel(new SettingsHarness().Model);
        Assert.False(pane.HasUpdates);
        Assert.False(pane.CanCheckForUpdates);
        Assert.Equal(string.Empty, pane.UpdateLine);
    }
}

public class WritingPaneModelTests
{
    [Fact]
    public async Task TheListsLoadInOrderWithCounts()
    {
        var pane = new WritingPaneModel(new SettingsHarness().Model);
        await pane.ReloadAsync();
        Assert.Equal(["Personal", "Nodo"], pane.Signatures.Select(item => item.Name));
        Assert.Equal("2 signatures", pane.SignatureCount);
        Assert.Equal("2 templates", pane.TemplateCount);
        var empty = new WritingPaneModel(new SettingsHarness(seededLibrary: false).Model);
        await empty.ReloadAsync();
        Assert.Equal("0 signatures", empty.SignatureCount);
    }

    [Fact]
    public async Task ASignatureIsAddedEditedAndDeleted()
    {
        var harness = new SettingsHarness(seededLibrary: false);
        var pane = new WritingPaneModel(harness.Model);
        await pane.ReloadAsync();
        var fresh = pane.NewSignature();
        Assert.Equal(0, fresh.Position);
        await pane.SaveAsync(fresh, "  Work  ", "Line one\n\nLine <three>");
        Assert.Equal("1 signature", pane.SignatureCount);
        var saved = pane.Signatures[0];
        Assert.Equal("Work", saved.Name);
        Assert.Equal("<div>Line one</div><div><br></div><div>Line &lt;three&gt;</div>", saved.BodyHtml);
        Assert.Equal("Line one\n\nLine <three>", WritingPaneModel.EditOf(saved).Body);
        await pane.SaveAsync(saved, "Work 2", "Changed");
        Assert.Single(pane.Signatures);
        Assert.Equal("Work 2", pane.Signatures[0].Name);
        pane.SelectedSignature = pane.Signatures[0].Id;
        await pane.DeleteSelectedSignatureAsync();
        Assert.Empty(pane.Signatures);
        Assert.Null(pane.SelectedSignature);
    }

    [Fact]
    public async Task ATemplateKeepsItsSubjectAndDropsAnEmptyOne()
    {
        var pane = new WritingPaneModel(new SettingsHarness(seededLibrary: false).Model);
        await pane.ReloadAsync();
        await pane.SaveAsync(pane.NewTemplate(), "Thanks", "Thank you", "Hello");
        Assert.Equal("Thank you", pane.Templates[0].Subject);
        var edit = WritingPaneModel.EditOf(pane.Templates[0]);
        Assert.True(edit.ShowsSubject);
        Assert.Equal("Edit Template", edit.Title);
        await pane.SaveAsync(pane.Templates[0], "Thanks", string.Empty, "Hello");
        Assert.Null(pane.Templates[0].Subject);
        Assert.Equal("New Signature", WritingPaneModel.EditOf(pane.NewSignature()).Title);
        Assert.False(LibraryEdit.CanSave("   "));
    }

    [Fact]
    public async Task DeletingWithNothingSelectedDoesNothing()
    {
        var pane = new WritingPaneModel(new SettingsHarness().Model);
        await pane.ReloadAsync();
        await pane.DeleteSelectedSignatureAsync();
        await pane.DeleteSelectedTemplateAsync();
        Assert.Equal(2, pane.Signatures.Count);
        Assert.Equal(2, pane.Templates.Count);
    }

    [Fact]
    public void TheBlocklistTakesOnlyNewAddressesInLowerCase()
    {
        var harness = new SettingsHarness();
        var pane = new WritingPaneModel(harness.Model);
        Assert.False(pane.AddToBlocklist("not an address"));
        Assert.True(pane.AddToBlocklist("  Noreply@Example.COM "));
        Assert.False(pane.AddToBlocklist("noreply@example.com"));
        Assert.Equal(["noreply@example.com"], harness.Preferences.App.Writing.AddressSuggestionBlocklist);
        pane.RemoveFromBlocklist("noreply@example.com");
        Assert.Empty(pane.Blocklist);
    }

    [Fact]
    public async Task ASignatureShowsTheDotOfTheAccountThatUsesItForNewMessages()
    {
        var harness = new SettingsHarness();
        var pane = new WritingPaneModel(harness.Model);
        await pane.ReloadAsync();
        var nodo = pane.Signatures.First(item => item.Id == "sig-nodo");
        Assert.Null(pane.DotAccount(nodo));
        harness.Model.EditAccount(SettingsHarness.Nodo, preferences => preferences with { NewMessageSignatureId = "sig-nodo" });
        Assert.Equal(SettingsHarness.Nodo, pane.DotAccount(nodo));
        Assert.Null(pane.DotAccount(pane.Signatures.First(item => item.Id == "sig-personal")));
    }
}

public class RichTextLiteTests
{
    [Fact]
    public void PlainTextRoundTripsThroughTheHtmlTheStoreKeeps()
    {
        foreach (var plain in new[] { "One line", "A\nB\n\nC", "1 < 2 & 3 > 2", string.Empty })
        {
            Assert.Equal(plain, RichTextLite.Plain(RichTextLite.Html(plain)));
        }
    }

    [Fact]
    public void ForeignHtmlLosesItsTagsAndKeepsTheText()
    {
        Assert.Equal("Hello\nWorld", RichTextLite.Plain("<p>Hello</p><p><b>World</b></p>"));
        Assert.Equal("Lia", RichTextLite.Plain("<div>Lia</div>"));
        Assert.Equal("a < b", RichTextLite.Plain("a < b"));
        Assert.Equal("Top", RichTextLite.FirstLine("<div>Top</div><div>Bottom</div>"));
    }
}

public class AccountPageModelTests
{
    [Fact]
    public void TheDescriptionIsWhatTheUserSetElseTheNameGoogleGave()
    {
        var harness = new SettingsHarness();
        var page = new AccountPageModel(harness.Model, harness.Accounts[1]);
        Assert.Equal("Nodo", page.Description);
        page.SetDescription("Work mail");
        Assert.Equal("Work mail", page.Description);
        page.SetDescription(string.Empty);
        Assert.Equal("Nodo", page.Description);
        Assert.Null(harness.Preferences.Account(SettingsHarness.Nodo).Description);
    }

    [Fact]
    public async Task NotificationsAndSignaturesAreStoredPerAccount()
    {
        var harness = new SettingsHarness();
        var page = new AccountPageModel(harness.Model, harness.Accounts[0]);
        await page.LoadAsync();
        Assert.Equal(2, page.Signatures.Count);
        page.SetNotify(NotifyScope.Important);
        page.SetSound(NotificationSound.None);
        page.SetNewMessageSignature("sig-personal");
        page.SetReplySignature("sig-nodo");
        var stored = new PreferencesStore(harness.Backend).Account(SettingsHarness.Personal);
        Assert.Equal(new AccountPreferences
        {
            Notify = NotifyScope.Important,
            Sound = NotificationSound.None,
            NewMessageSignatureId = "sig-personal",
            ReplySignatureId = "sig-nodo",
        }, stored);
        Assert.Equal(NotifyScope.Inbox, harness.Preferences.Account(SettingsHarness.Nodo).Notify);
    }

    [Fact]
    public async Task OnlyAnExpiredAccountAsksForANewAppPassword()
    {
        var harness = new SettingsHarness();
        Assert.False(new AccountPageModel(harness.Model, harness.Accounts[0]).NeedsSignIn);
        var expired = new AccountPageModel(harness.Model, harness.Accounts[2]);
        Assert.True(expired.NeedsSignIn);
        await expired.UpdateAppPasswordAsync("abcd efgh ijkl mnop");
        Assert.False(expired.Updating);
        Assert.Null(expired.Problem);
        Assert.Equal([(harness.Accounts[2].Id, "abcd efgh ijkl mnop")], harness.Admin.PasswordUpdates);
    }

    [Fact]
    public void EditingSignaturesGoesToTheWritingPanel()
    {
        var harness = new SettingsHarness();
        harness.Model.Select(AccountScope.ForAccount(SettingsHarness.Personal));
        new AccountPageModel(harness.Model, harness.Accounts[0]).EditSignatures();
        Assert.True(harness.Model.Scope.IsAll);
        Assert.Equal(AppPane.Writing, harness.Model.AppPane);
    }
}
