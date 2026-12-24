using GNative.Core.Preferences;
using GNative.Desktop.Settings;

namespace GNative.Desktop.Tests.Settings;

public class AiPaneModelTests
{
    [Fact]
    public void TheChoiceFollowsTheStoredPreferences()
    {
        Assert.Equal(AiChoice.Off, AiChoices.From(new AIPreferences()));
        Assert.Equal(AiChoice.Anthropic, AiChoices.From(new AIPreferences { Enabled = true }));
        Assert.Equal(AiChoice.OpenAI, AiChoices.From(new AIPreferences { Enabled = true, Provider = AIProvider.Openai }));
        Assert.Equal(AiChoice.Compatible, AiChoices.From(new AIPreferences { Enabled = true, Provider = AIProvider.OpenAICompatible }));
        Assert.Equal(AiChoice.ClaudeCode, AiChoices.From(new AIPreferences { Enabled = true, Provider = AIProvider.LocalAgent }));
        Assert.Equal(AiChoice.Codex, AiChoices.From(new AIPreferences { Enabled = true, Provider = AIProvider.Codex }));
        Assert.Equal(AiChoice.Off, AiChoices.From(new AIPreferences { Enabled = true, Provider = AIProvider.Google }));
    }

    [Fact]
    public void ChangingTheProviderClearsTheModelButTheSameProviderKeepsIt()
    {
        var harness = new SettingsHarness();
        harness.Model.Edit(app => app with { Ai = app.Ai with { Enabled = true, Model = "claude-opus-5-5" } });
        var pane = new AiPaneModel(harness.Model);
        pane.SetChoice(AiChoice.Anthropic);
        Assert.Equal("claude-opus-5-5", harness.Preferences.App.Ai.Model);
        pane.SetChoice(AiChoice.Codex);
        Assert.Equal(AIProvider.Codex, harness.Preferences.App.Ai.Provider);
        Assert.Equal(string.Empty, harness.Preferences.App.Ai.Model);
        pane.SetChoice(AiChoice.Off);
        Assert.False(harness.Preferences.App.Ai.Enabled);
        Assert.Equal(AIProvider.Codex, harness.Preferences.App.Ai.Provider);
    }

    [Fact]
    public async Task ACliChoiceFindsTheToolsAndTheModels()
    {
        var harness = new SettingsHarness();
        var pane = new AiPaneModel(harness.Model);
        pane.SetChoice(AiChoice.ClaudeCode);
        await pane.RefreshAsync();
        Assert.True(pane.ToolsChecked);
        Assert.Equal(CliState.Ready, pane.Info(CliTool.Claude)?.State);
        Assert.Equal("not found", AiPaneModel.StatusText(pane.Info(CliTool.Codex)));
        Assert.Equal("checking…", AiPaneModel.StatusText(null));
        Assert.Equal(3, pane.Models.Count);
        Assert.True(pane.ShowsModel);
    }

    [Fact]
    public void CodexHasNoMaxEffort()
    {
        var harness = new SettingsHarness();
        var pane = new AiPaneModel(harness.Model);
        pane.SetChoice(AiChoice.Codex);
        Assert.DoesNotContain(AIEffortChoice.Max, pane.EffortLevels);
        pane.SetChoice(AiChoice.ClaudeCode);
        Assert.Contains(AIEffortChoice.Max, pane.EffortLevels);
        Assert.Equal(AIEffortChoice.Default, pane.EffortLevels[0]);
    }

    [Fact]
    public async Task AKeyIsSavedAndRemovedAndTheDraftIsCleared()
    {
        var harness = new SettingsHarness();
        var pane = new AiPaneModel(harness.Model);
        pane.SetChoice(AiChoice.Anthropic);
        await pane.RefreshAsync();
        Assert.False(pane.KeySaved);
        Assert.False(pane.CanSaveKey);
        pane.KeyDraft = "  fake-key  ";
        Assert.True(pane.CanSaveKey);
        await pane.SaveKeyAsync();
        Assert.True(pane.KeySaved);
        Assert.Equal(string.Empty, pane.KeyDraft);
        Assert.True(harness.Ai.HasKey(AIProvider.Anthropic));
        pane.RemoveKey();
        Assert.False(pane.KeySaved);
        Assert.False(harness.Ai.HasKey(AIProvider.Anthropic));
    }

    [Fact]
    public async Task TheConnectionTestReportsTheResult()
    {
        var harness = new SettingsHarness();
        var pane = new AiPaneModel(harness.Model);
        pane.SetChoice(AiChoice.Anthropic);
        await pane.TestAsync();
        Assert.Equal(ConnectionState.Ok, pane.Connection.State);
        Assert.Equal(1.2, pane.Connection.Seconds);
        harness.Ai.Result = ConnectionResult.Failed("No key saved.");
        await pane.TestAsync();
        Assert.Equal(ConnectionState.Failed, pane.Connection.State);
        pane.SetChoice(AiChoice.Off);
        Assert.Equal(ConnectionState.Idle, pane.Connection.State);
    }

    [Fact]
    public void TheTitlesAndDestinationsCoverEveryChoice()
    {
        foreach (var choice in Enum.GetValues<AiChoice>())
        {
            Assert.NotEmpty(choice.Title());
            Assert.NotEmpty(choice.Destination());
        }

        Assert.True(AiChoice.Compatible.UsesKey() && !AiChoice.Codex.UsesKey());
        Assert.True(AiChoice.Codex.IsCli() && !AiChoice.Anthropic.IsCli());
        Assert.Null(AiChoice.Off.Provider());
        Assert.Equal("Claude", CliTool.Claude.Title());
    }
}
