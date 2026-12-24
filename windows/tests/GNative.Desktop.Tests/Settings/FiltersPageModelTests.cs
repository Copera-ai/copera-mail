using GNative.Core.Preferences;
using GNative.Desktop.Settings;

namespace GNative.Desktop.Tests.Settings;

public class FiltersPageModelTests
{
    private static FilterDraft Draft(string from, string? label = null) => new()
    {
        From = from,
        SkipInbox = true,
        ApplyLabel = label is not null,
        LabelId = label,
        LabelName = label is null ? null : "Incidents",
    };

    private static (SettingsHarness Harness, FiltersPageModel Page) Make()
    {
        var harness = new SettingsHarness();
        return (harness, new FiltersPageModel(harness.Model, harness.Accounts[0]));
    }

    [Fact]
    public async Task TheListLoadsAndTheFirstFilterIsSelected()
    {
        var (harness, page) = Make();
        await harness.Admin.SaveFilterAsync(Draft("sentry.io"), null, SettingsHarness.Personal);
        await page.LoadAsync();
        Assert.True(page.Loaded);
        Assert.Equal("1 filter", page.Count);
        Assert.Equal(page.Filters[0].Id, page.Selection);
        Assert.Equal("sentry.io", page.Draft?.From);
        Assert.Equal(1, harness.Model.FilterCount(SettingsHarness.Personal));
        Assert.Equal("Filters in Personal", page.ListTitle);
        Assert.Equal(4, page.Labels.Count);
    }

    [Fact]
    public async Task AnEmptyAccountShowsNoEditorUntilNewIsPressed()
    {
        var (_, page) = Make();
        await page.LoadAsync();
        Assert.Null(page.Draft);
        Assert.Equal("0 filters", page.Count);
        page.StartNew();
        Assert.True(page.IsNew);
        Assert.Equal("New Filter", page.EditorTitle);
        Assert.Equal("Add at least one thing to match.", page.Message);
        Assert.False(page.CanSave);
        page.Cancel();
        Assert.Null(page.Draft);
        Assert.False(page.IsNew);
    }

    [Fact]
    public async Task SavingANewFilterAddsItAndSelectsIt()
    {
        var (_, page) = Make();
        await page.LoadAsync();
        page.StartNew();
        page.Edit(draft => draft with { From = "invoices.example", MarkRead = true });
        Assert.True(page.CanSave);
        await page.SaveAsync();
        Assert.Equal("1 filter", page.Count);
        Assert.Equal(page.Filters[0].Id, page.Selection);
        Assert.False(page.IsNew);
        Assert.Equal("Edit Filter", page.EditorTitle);
        Assert.Null(page.Error);
    }

    [Fact]
    public async Task EditingAFilterKeepsItsIdAndCancelGoesBackToTheSavedOne()
    {
        var (harness, page) = Make();
        await harness.Admin.SaveFilterAsync(Draft("a.example"), null, SettingsHarness.Personal);
        await page.LoadAsync();
        var id = page.Selection;
        page.Edit(draft => draft with { From = "b.example" });
        page.Cancel();
        Assert.Equal("a.example", page.Draft?.From);
        page.Edit(draft => draft with { From = "b.example" });
        await page.SaveAsync();
        Assert.Equal(id, page.Selection);
        Assert.Single(page.Filters);
        Assert.Equal("b.example", page.Filters[0].Draft.From);
    }

    [Fact]
    public async Task AFailedSaveKeepsTheDraftAndSaysSo()
    {
        var (harness, page) = Make();
        await page.LoadAsync();
        page.StartNew();
        page.Edit(draft => draft with { From = "a.example", Star = true });
        harness.Admin.FailWrites = true;
        await page.SaveAsync();
        Assert.Equal("Gmail could not save the filter. Try again.", page.Error);
        Assert.Equal("Gmail could not save the filter. Try again.", page.Message);
        Assert.Equal("a.example", page.Draft?.From);
        Assert.True(page.IsNew);
        Assert.False(page.Saving);
        harness.Admin.FailWrites = false;
        await page.SaveAsync();
        Assert.Null(page.Error);
        Assert.Equal("1 filter", page.Count);
    }

    [Fact]
    public async Task DeletingRemovesTheFilterAndAFailedDeleteKeepsIt()
    {
        var (harness, page) = Make();
        await harness.Admin.SaveFilterAsync(Draft("a.example"), null, SettingsHarness.Personal);
        await harness.Admin.SaveFilterAsync(Draft("b.example"), null, SettingsHarness.Personal);
        await page.LoadAsync();
        harness.Admin.FailWrites = true;
        await page.DeleteSelectedAsync();
        Assert.Equal("Gmail could not delete the filter.", page.Error);
        Assert.Equal(2, page.Filters.Count);
        harness.Admin.FailWrites = false;
        await page.DeleteSelectedAsync();
        Assert.Single(page.Filters);
        Assert.Equal(1, harness.Model.FilterCount(SettingsHarness.Personal));
    }

    [Fact]
    public async Task PickingALabelSwitchesApplyLabelOnAndFillsTheName()
    {
        var (_, page) = Make();
        await page.LoadAsync();
        page.StartNew();
        page.SetLabel("label-travel");
        Assert.True(page.Draft?.ApplyLabel);
        Assert.Equal("Travel", page.Draft?.LabelName);
        page.SetLabel(null);
        Assert.True(page.Draft?.ApplyLabel);
        Assert.Null(page.Draft?.LabelId);
        page.Edit(draft => draft with { From = "a.example" });
        Assert.Equal("Choose a label to apply.", page.Message);
    }

    [Fact]
    public async Task AProposedFilterOpensInTheEditor()
    {
        var (_, page) = Make();
        FilterPrefill.Shared.Propose(SettingsHarness.Nodo, Draft("someone@example.org"));
        await page.LoadAsync();
        Assert.Null(page.Draft);
        var nodoPage = new FiltersPageModel(new SettingsHarness().Model, new SettingsHarness().Accounts[1]);
        await nodoPage.LoadAsync();
        Assert.True(nodoPage.IsNew);
        Assert.Equal("someone@example.org", nodoPage.Draft?.From);
        Assert.Null(FilterPrefill.Shared.Take(SettingsHarness.Nodo));
    }
}
