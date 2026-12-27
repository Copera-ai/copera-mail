using GNative.Core.Mail;
using GNative.Desktop.Launch;
using GNative.Desktop.Mail;
using GNative.Desktop.Updates;
using GNative.Desktop.ViewModels;
using GNative.Updates;

namespace GNative.Desktop.Tests;

public sealed class UpdatesModelTests
{
    private sealed class FakeUpdates : IUpdateService
    {
        public event EventHandler? StatusChanged;

        public string? CurrentVersion => "1.2.0";

        public UpdateStatus Status { get; private set; } = new() { Phase = UpdatePhase.Idle };

        public bool AutomaticChecks { get; set; }

        public int Restarts { get; private set; }

        public void Set(UpdateStatus status)
        {
            Status = status;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Start()
        {
        }

        public Task CheckAsync() => Task.CompletedTask;

        public Task<bool> RestartToUpdateAsync()
        {
            Restarts++;
            return Task.FromResult(true);
        }

        public bool IsRestarting => false;

        public bool ApplyOnExit() => false;

        public void CancelRestart()
        {
        }

        public void Dispose()
        {
        }
    }

    private static UpdateStatus Ready(string version, string? notes = null) =>
        new() { Phase = UpdatePhase.ReadyToRestart, Version = version, Notes = notes };

    [Fact]
    public void The_window_opens_once_per_version()
    {
        var service = new FakeUpdates();
        using var model = new UpdatesModel(service, "0.0.0");
        var prompts = new List<UpdatePrompt>();
        model.PromptRequested += (_, prompt) => prompts.Add(prompt);

        service.Set(Ready("1.3.0", "- **Faster** search"));
        Assert.Single(prompts);
        Assert.Equal("A new version of Copera Mail is available", prompts[0].Title);
        Assert.Equal("Copera Mail 1.3.0 is ready. You have 1.2.0.", prompts[0].Summary);
        Assert.Equal("Restart and Update", prompts[0].RestartText);
        Assert.Equal("Later", prompts[0].LaterText);

        // The same version again (a status change, the retry timer) does not ask twice.
        service.Set(Ready("1.3.0", "- **Faster** search") with { Progress = 100 });
        Assert.False(model.TryPrompt());
        Assert.Single(prompts);

        // A newer version asks again.
        service.Set(Ready("1.4.0"));
        Assert.Equal(2, prompts.Count);
        Assert.Equal("1.4.0", prompts[1].Version);
    }

    [Fact]
    public void Later_only_closes_the_window_and_the_rail_item_opens_it_again()
    {
        var service = new FakeUpdates();
        using var model = new UpdatesModel(service, "0.0.0");
        var prompts = new List<UpdatePrompt>();
        model.PromptRequested += (_, prompt) => prompts.Add(prompt);
        service.Set(Ready("1.3.0"));
        Assert.Single(prompts);

        // Later: nothing to do. The version is not offered by itself again in this run, and the rail item stays.
        Assert.False(model.TryPrompt());
        Assert.True(model.IsReady);
        Assert.Single(prompts);

        Assert.True(model.ShowPrompt());
        Assert.Equal(2, prompts.Count);
        Assert.Equal(0, service.Restarts);

        // The next launch is a new model: it asks again for the update that is still pending.
        service.Set(Ready("1.3.0"));
        using var relaunched = new UpdatesModel(service, "0.0.0");
        var again = new List<UpdatePrompt>();
        relaunched.PromptRequested += (_, prompt) => again.Add(prompt);
        Assert.True(relaunched.TryPrompt());
        Assert.Single(again);
    }

    [Fact]
    public void An_open_composer_defers_the_window_until_it_is_closed()
    {
        var service = new FakeUpdates();
        using var model = new UpdatesModel(service, "0.0.0");
        var composing = true;
        model.IsComposing = () => composing;
        var prompts = new List<UpdatePrompt>();
        model.PromptRequested += (_, prompt) => prompts.Add(prompt);

        service.Set(Ready("1.3.0"));
        Assert.Empty(prompts);
        Assert.False(model.TryPrompt());
        Assert.True(model.IsReady);

        composing = false;
        Assert.True(model.TryPrompt());
        Assert.Single(prompts);
    }

    [Fact]
    public void A_window_that_could_not_open_is_asked_again()
    {
        var service = new FakeUpdates();
        using var model = new UpdatesModel(service, "0.0.0");
        Assert.False(model.TryPrompt());
        service.Set(Ready("1.3.0"));
        var prompts = new List<UpdatePrompt>();
        model.PromptRequested += (_, prompt) => prompts.Add(prompt);
        Assert.True(model.TryPrompt());
        model.Defer("1.3.0");
        Assert.True(model.TryPrompt());
        Assert.Equal(2, prompts.Count);
    }

    [Fact]
    public void Without_release_notes_the_window_has_no_whats_new_block()
    {
        var service = new FakeUpdates();
        using var model = new UpdatesModel(service, "0.0.0");
        UpdatePrompt? prompt = null;
        model.PromptRequested += (_, shown) => prompt = shown;

        service.Set(Ready("1.3.0"));
        Assert.NotNull(prompt);
        Assert.False(prompt.HasNotes);

        Assert.True(model.ShowPrompt());
        service.Set(Ready("1.5.0", "   \n"));
        Assert.False(prompt.HasNotes);
        Assert.Null(new UpdatesModel(new FakeUpdates(), "0.0.0").Prompt);
    }

    [Fact]
    public void Release_notes_show_bullets_bold_and_plain_text_and_never_markup()
    {
        var blocks = ReleaseNotes.Parse("""
            ## What's new

            - **Faster** search <b>now</b>
            * Plain bullet with [a link](https://example.com/x)
            Some text with a lone ** marker
            """);
        Assert.Equal(
            [ReleaseNoteKind.Heading, ReleaseNoteKind.Bullet, ReleaseNoteKind.Bullet, ReleaseNoteKind.Paragraph],
            blocks.Select(block => block.Kind));
        Assert.All(blocks[0].Runs, run => Assert.True(run.Bold));

        Assert.Equal(
            [new ReleaseNoteRun("Faster", true), new ReleaseNoteRun(" search <b>now</b>", false)],
            blocks[1].Runs);
        Assert.Equal([new ReleaseNoteRun("Plain bullet with a link", false)], blocks[2].Runs);
        Assert.Equal([new ReleaseNoteRun("Some text with a lone ** marker", false)], blocks[3].Runs);
        Assert.Empty(ReleaseNotes.Parse(null));
        Assert.Empty(ReleaseNotes.Parse(" \n\n"));
    }

    [Fact]
    public void The_fake_update_option_is_a_flag()
    {
        Assert.True(LaunchOptions.Parse(["--fake-update"]).FakeUpdate);
        Assert.False(LaunchOptions.Parse([]).FakeUpdate);
        Assert.True(LaunchOptions.Parse(["--show-original"]) is { ShowOriginal: true, Fixtures: true });
        Assert.False(LaunchOptions.Parse([]).ShowOriginal);
        Assert.Equal(UpdatePhase.ReadyToRestart, new PreviewUpdates().Status.Phase);
    }

    [Fact]
    public void The_preview_label_names_the_version_of_the_app()
    {
        using var model = new UpdatesModel(new FakeUpdates(), "0.0.0");
        Assert.Equal("Preview · sample data", model.PreviewLabel);
        Assert.Contains("1.2.0", model.PreviewToolTip, StringComparison.Ordinal);
    }

    [Fact]
    public void A_development_build_uses_the_version_it_was_given()
    {
        using var model = new UpdatesModel(new NoUpdates(), "0.1.0");
        Assert.Contains("0.1.0", model.PreviewToolTip, StringComparison.Ordinal);
        Assert.False(model.IsReady);
    }

    [Fact]
    public async Task The_restart_item_appears_only_when_an_update_is_ready()
    {
        var service = new FakeUpdates();
        using var model = new UpdatesModel(service, "0.0.0");
        var changed = new List<string?>();
        model.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.False(model.IsReady);

        service.Set(new() { Phase = UpdatePhase.Downloading, Version = "1.3.0", Progress = 40 });
        Assert.False(model.IsReady);

        service.Set(new() { Phase = UpdatePhase.ReadyToRestart, Version = "1.3.0" });
        Assert.True(model.IsReady);
        Assert.Equal("Restart to update", model.RestartLabel);
        Assert.Equal("Copera Mail 1.3.0 is ready — restart to update", model.RestartToolTip);
        Assert.Contains(string.Empty, changed);

        Assert.True(await model.RestartAsync());
        Assert.Equal(1, service.Restarts);

        service.Set(new() { Phase = UpdatePhase.Failed, Failure = UpdateFailure.CheckFailed });
        Assert.False(model.IsReady);
    }

    [Fact]
    public void The_main_window_model_carries_the_updates_model()
    {
        var service = new FakeUpdates();
        using var updates = new UpdatesModel(service, "0.0.0");
        var model = new MainWindowViewModel(new FixtureMailSource(), TimeZoneInfo.Utc, FixtureMailSource.TintOf, updates);
        Assert.Same(updates, model.Updates);
        Assert.False(new MainWindowViewModel(new FixtureMailSource(), TimeZoneInfo.Utc, FixtureMailSource.TintOf).Updates.IsReady);
    }

    [Theory]
    [InlineData("http://127.0.0.1:8080/", true)]
    [InlineData("http://127.0.0.1:8080", true)]
    [InlineData("http://[::1]:9/feed/", true)]
    [InlineData("https://127.0.0.1:8080/", false)]
    [InlineData("http://example.com/", false)]
    [InlineData("http://localhost:8080/", false)]
    [InlineData("http://192.168.1.5:8080/", false)]
    [InlineData("http://user@127.0.0.1:8080/", false)]
    [InlineData("file:///C:/feed", false)]
    [InlineData("not a url", false)]
    public void The_update_feed_option_accepts_local_http_only(string url, bool accepted)
    {
        var options = LaunchOptions.Parse(["--update-feed", url]);
        Assert.Equal(accepted ? url : null, options.UpdateFeed);
        Assert.Equal(accepted ? 0 : 2, options.Unrecognized.Count);
    }

    [Fact]
    public void The_update_log_keeps_one_line_per_event_and_never_throws()
    {
        var folder = Path.Combine(Path.GetTempPath(), "copera-mail-updatelog-" + Guid.NewGuid().ToString("N"));
        try
        {
            UpdateLog.Append(folder, "update 1.3.0: ready", new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero));
            var text = File.ReadAllText(Path.Combine(folder, "updates.log"));
            Assert.Equal("2026-12-24T10:00:00.0000000Z update 1.3.0: ready\n", text);
            UpdateLog.Append(Path.Combine(folder, "updates.log", "nested"), "x", DateTimeOffset.UtcNow);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
