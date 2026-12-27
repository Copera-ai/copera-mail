using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Desktop.Composer;
using static GNative.Desktop.Tests.Composer.ComposerFixtures;

namespace GNative.Desktop.Tests.Composer;

internal sealed class FakeScriptHost : IScriptHost
{
    public List<string> Scripts { get; } = [];

    public Dictionary<string, string> Results { get; } = [];

    public Task<string?> ExecuteAsync(string script)
    {
        Scripts.Add(script);
        foreach (var (call, result) in Results)
        {
            if (script.Contains(call, StringComparison.Ordinal))
            {
                return Task.FromResult<string?>(result);
            }
        }

        return Task.FromResult<string?>("null");
    }
}

internal sealed class FakeAi : IAiComposeService
{
    public AiAvailability Availability { get; set; } = AiAvailability.Ready;

    public string[] Chunks { get; set; } = ["Hi Ana,\n", "see you Friday."];

    public bool Fail { get; set; }

    public List<AiDraftRequest> Drafts { get; } = [];

    public List<AiRefineRequest> Refines { get; } = [];

    public Task<AiAvailability> AvailabilityAsync(CancellationToken cancellationToken = default) => Task.FromResult(Availability);

    public async IAsyncEnumerable<string> DraftAsync(AiDraftRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Drafts.Add(request);
        foreach (var chunk in Chunks)
        {
            await Task.Yield();
            yield return chunk;
        }

        if (Fail)
        {
            throw new AiComposeException();
        }
    }

    public async IAsyncEnumerable<string> RefineAsync(AiRefineRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Refines.Add(request);
        foreach (var chunk in Chunks)
        {
            await Task.Yield();
            yield return chunk;
        }
    }

    public Task<AiSenderPick?> PickSenderAsync(string prompt, IReadOnlyList<ComposerSender> among, CancellationToken cancellationToken = default) =>
        Task.FromResult<AiSenderPick?>(new AiSenderPick(among[^1], "Tomás"));
}

internal sealed class FakeToasts : IComposerToasts
{
    public List<(ComposerToast Toast, Action? Action)> Shown { get; } = [];

    public void Show(ComposerToast toast, Action? action = null) => Shown.Add((toast, action));
}

public class ComposerEditorControllerTests
{
    private const string Ready = """{"type":"ready"}""";

    [Fact]
    public async Task CallsWaitForTheReadyMessageAndKeepTheirOrder()
    {
        var host = new FakeScriptHost();
        var editor = new ComposerEditorController(host);
        editor.SetContent("<div>a</div>");
        editor.SetSignature("<div>sig</div>");
        var text = editor.UserTextAsync();
        await Task.Delay(30);
        Assert.Empty(host.Scripts);
        host.Results["userText"] = "\"hello\"";
        editor.Receive(Ready);
        Assert.Equal("hello", await text);
        Assert.Equal(3, host.Scripts.Count);
        Assert.StartsWith("window.gnComposer.setContent(", host.Scripts[0], StringComparison.Ordinal);
        Assert.StartsWith("window.gnComposer.setSignature(", host.Scripts[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheThemeIsAppliedWhenThePageIsReady()
    {
        var host = new FakeScriptHost();
        var editor = new ComposerEditorController(host, new ComposerTheme("#010203", "#ffffff", "#999999", "#cccccc", "#0000ff", false));
        editor.Receive(Ready);
        await editor.HtmlAsync();
        Assert.Contains(host.Scripts, script => script.Contains("--gn-text", StringComparison.Ordinal) && script.Contains("#010203", StringComparison.Ordinal));
    }

    [Fact]
    public void MessagesFromThePageBecomeEvents()
    {
        var editor = new ComposerEditorController(new FakeScriptHost());
        var log = new List<string>();
        editor.Changed += () => log.Add("change");
        editor.EmptyChanged += empty => log.Add("empty:" + empty);
        editor.AiBarRequested += () => log.Add("ai");
        editor.ImageBytesChanged += bytes => log.Add("img:" + bytes);
        editor.Receive("""{"type":"change"}""");
        editor.Receive("""{"type":"empty","empty":false}""");
        editor.Receive("""{"type":"aiBar"}""");
        editor.Receive("""{"type":"images","bytes":9}""");
        editor.Receive("""{"type":"evil"}""");
        Assert.Equal(["change", "empty:False", "ai", "img:9"], log);
    }

    [Fact]
    public async Task SerializeSendsTheSignatureAsData()
    {
        var host = new FakeScriptHost { Results = { ["serialize"] = "\"<div>x</div>\"" } };
        var editor = new ComposerEditorController(host);
        editor.Receive(Ready);
        Assert.Equal("<div>x</div>", await editor.SerializeAsync(new SerializeOptions("<div>sig</div>", true)));
        Assert.Contains("\"signatureAfterQuote\":true", host.Scripts[^1], StringComparison.Ordinal);
    }
}

public class ComposerSessionTests
{
    private static (ComposerSession Session, FakeScriptHost Host, ComposerEditorController Editor, FakeAi Ai) Make(ComposerModel? model = null)
    {
        var host = new FakeScriptHost();
        var editor = new ComposerEditorController(host);
        editor.Receive("""{"type":"ready"}""");
        var ai = new FakeAi();
        return (new ComposerSession(model ?? Composer(), editor, ai), host, editor, ai);
    }

    private static ComposerModel Composer() => ComposerFixtures.Make(to: [new EmailAddress("tomas@nodo.example")]);

    [Fact]
    public async Task StartPutsTheBodyAndTheSignatureInTheEditorOnce()
    {
        var (session, host, editor, _) = Make();
        session.Start();
        session.Start();
        await editor.HtmlAsync();
        Assert.Equal(1, host.Scripts.Count(script => script.Contains("setContent", StringComparison.Ordinal)));
        Assert.Equal(1, host.Scripts.Count(script => script.Contains("setSignature", StringComparison.Ordinal)));
        Assert.Contains(host.Scripts, script => script.Contains("focusStart", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnEditSavesTheDraftAfterTheDelay()
    {
        var model = Composer();
        var (session, host, _, _) = Make(model);
        var intents = new List<ComposerIntent>();
        model.OnIntent = intents.Add;
        host.Results["html"] = "\"<div>Hi</div>\"";
        host.Results["plainText"] = "\"Hi\"";
        model.Subject = "Hello";
        var editor = (ComposerEditorController)session.Editor;
        editor.Receive("""{"type":"change"}""");
        await session.SaveTask;
        var save = Assert.IsType<ComposerIntent.SaveDraft>(Assert.Single(intents));
        Assert.Equal("<div>Hi</div>", save.Draft.Html);
        Assert.Equal(DraftStateKind.Saving, model.DraftState.Kind);
    }

    [Fact]
    public async Task ANewEditReplacesAPendingSave()
    {
        var model = Composer();
        var (session, host, _, _) = Make(model);
        var saves = 0;
        model.OnIntent = intent => saves += intent is ComposerIntent.SaveDraft ? 1 : 0;
        host.Results["html"] = "\"x\"";
        var editor = (ComposerEditorController)session.Editor;
        editor.Receive("""{"type":"change"}""");
        var first = session.SaveTask;
        editor.Receive("""{"type":"change"}""");
        await session.SaveTask;
        await first;
        Assert.Equal(1, saves);
    }

    [Fact]
    public async Task AttachingReadsTheFileAndRemovingForgetsIt()
    {
        var path = Path.Combine(Path.GetTempPath(), "gn-test-" + Guid.NewGuid().ToString("N") + ".pdf");
        await File.WriteAllBytesAsync(path, new byte[1500]);
        try
        {
            var (session, _, _, _) = Make();
            session.Attach([path, path + ".missing"]);
            var attachment = Assert.Single(session.Model.Attachments);
            Assert.Equal("application/pdf", attachment.MimeType);
            Assert.Equal(1500, attachment.ByteCount);
            Assert.Equal(path, session.PathFor(attachment.Id));
            session.Remove(attachment);
            Assert.Empty(session.Model.Attachments);
            Assert.Null(session.PathFor(attachment.Id));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ADraftStreamsIntoTheEditorAndCanBeUndone()
    {
        var (session, host, _, ai) = Make();
        host.Results["userText"] = "\"\"";
        host.Results["aiDraftFinish"] = "true";
        host.Results["aiUndo"] = "true";
        session.Model.AiPrompt = "Tell Tomás I'm in";
        await session.SubmitAiAsync();
        Assert.Equal("Tell Tomás I'm in", Assert.Single(ai.Drafts).Prompt);
        Assert.Equal(2, host.Scripts.Count(script => script.Contains("aiDraftChunk", StringComparison.Ordinal)));
        Assert.True(session.AiCanUndo);
        Assert.False(session.Model.IsAiWriting);
        Assert.Equal(AiBarStage.Refine, session.AiStage);
        await session.UndoAiAsync();
        Assert.False(session.AiCanUndo);
        Assert.True(session.AiCanRedo);
    }

    [Fact]
    public async Task WithTextInTheBodyTheAiRefinesIt()
    {
        var (session, host, _, ai) = Make();
        host.Results["userText"] = "\"hey ana, cant make friday\"";
        host.Results["aiBegin"] = "\"hey ana, cant make friday\"";
        host.Results["aiDraftFinish"] = "true";
        await session.ApplyAsync(AiRefineAction.Shorter);
        var request = Assert.Single(ai.Refines);
        Assert.Equal("hey ana, cant make friday", request.Text);
        Assert.Equal(AiRefineAction.Shorter.Instruction(), request.Instruction);
        Assert.Empty(ai.Drafts);
    }

    [Fact]
    public async Task WithoutAProviderTheBarOffersSetup()
    {
        var (session, _, _, ai) = Make();
        ai.Availability = AiAvailability.NotConfigured;
        await session.SubmitAiAsync();
        Assert.True(session.AiNotConfigured);
        Assert.False(session.Model.IsAiWriting);
    }

    [Fact]
    public async Task AFailedStreamShowsAnErrorAndLeavesTheBody()
    {
        var (session, host, _, ai) = Make();
        host.Results["userText"] = "\"\"";
        ai.Fail = true;
        session.Model.AiPrompt = "x";
        await session.SubmitAiAsync();
        Assert.Equal("Couldn’t write the draft.", session.AiError);
        Assert.Contains(host.Scripts, script => script.Contains("aiDraftCancel", StringComparison.Ordinal));
        Assert.Equal(AiBarStage.Idle, session.AiStage);
    }

    [Fact]
    public async Task AnEmptyDescriptionOnANewMessageDoesNothing()
    {
        var (session, host, _, ai) = Make();
        host.Results["userText"] = "\"\"";
        await session.SubmitAiAsync();
        Assert.Empty(ai.Drafts);
        Assert.Equal(AiBarStage.Idle, session.AiStage);
    }

    [Fact]
    public void RatingTwiceClearsIt()
    {
        var (session, _, _, _) = Make();
        session.Rate(AiFeedback.Up);
        Assert.Equal(AiFeedback.Up, session.Feedback);
        session.Rate(AiFeedback.Up);
        Assert.Null(session.Feedback);
    }
}

public class ComposerHubTests
{
    private static (ComposerHub Hub, FakeToasts Toasts, FakeBackend Backend, FakeScriptHost Host) Make()
    {
        var toasts = new FakeToasts();
        var backend = new FakeBackend();
        var host = new FakeScriptHost();
        var hub = new ComposerHub(
            toasts,
            new FakeAi(),
            model =>
            {
                var editor = new ComposerEditorController(host);
                editor.Receive("""{"type":"ready"}""");
                return new ComposerSession(model, editor, new FakeAi());
            },
            () => Now,
            Zone)
        {
            Signatures = Signatures,
        };
        hub.SetSenders(Senders);
        hub.Attach(backend, new FakeAi(), () => TimeSpan.FromSeconds(5));
        return (hub, toasts, backend, host);
    }

    [Fact]
    public void ComposeOpensOnePanelAtATime()
    {
        var (hub, _, _, _) = Make();
        hub.Compose();
        var first = hub.Panel;
        hub.Compose([new EmailAddress("tomas@nodo.example")]);
        Assert.NotSame(first, hub.Panel);
        Assert.Equal(["tomas@nodo.example"], hub.Panel!.To.Select(a => a.Email));
    }

    [Fact]
    public void PopOutMovesThePanelToAWindow()
    {
        var (hub, _, _, _) = Make();
        hub.Compose();
        var model = hub.Panel!;
        hub.PopOut(model);
        Assert.Null(hub.Panel);
        Assert.True(hub.Windows.ContainsKey(model.Id));
        hub.CloseWindow(model.Id);
        Assert.Empty(hub.Windows);
    }

    [Fact]
    public async Task SendingQueuesTheMessageWithAnUndoToast()
    {
        var (hub, toasts, backend, host) = Make();
        host.Results["serialize"] = "\"<div>Hi</div>\"";
        host.Results["plainText"] = "\"Hi\"";
        hub.Compose([new EmailAddress("tomas@nodo.example")]);
        var model = hub.Panel!;
        var closed = false;
        await hub.SendAsync(model, () => closed = true);
        Assert.True(closed);
        Assert.Null(hub.Panel);
        Assert.Single(backend.Sent);
        var (toast, undo) = Assert.Single(toasts.Shown);
        Assert.Equal(ComposerToastKind.Sending, toast.Kind);
        Assert.Equal("Undo", toast.ActionTitle);

        undo!();
        await Task.Delay(50);
        Assert.Same(model, hub.Panel);
        Assert.True(model.IsRestored);
        Assert.Equal(["tomas@nodo.example"], model.To.Select(a => a.Email));
    }

    [Fact]
    public async Task ASendWithoutARecipientOnlyShowsAToast()
    {
        var (hub, toasts, backend, _) = Make();
        hub.Compose();
        await hub.SendAsync(hub.Panel!);
        Assert.Empty(backend.Sent);
        Assert.Equal("Add a recipient before sending.", Assert.Single(toasts.Shown).Toast.Message);
        Assert.NotNull(hub.Panel);
    }

    [Fact]
    public async Task AFailedSendBringsTheMessageBackWithRetry()
    {
        var (hub, toasts, backend, host) = Make();
        backend.Fail = true;
        host.Results["serialize"] = "\"<div>Hi</div>\"";
        hub.Compose([new EmailAddress("tomas@nodo.example")]);
        var model = hub.Panel!;
        await hub.SendAsync(model);
        var (toast, _) = Assert.Single(toasts.Shown);
        Assert.Equal(ComposerToastKind.Failure, toast.Kind);
        Assert.Equal("Retry", toast.ActionTitle);
        Assert.Same(model, hub.Panel);
    }

    [Fact]
    public async Task DiscardingAMessageOffersUndoThatBringsItBack()
    {
        var (hub, toasts, _, host) = Make();
        host.Results["html"] = "\"<div>Draft</div>\"";
        host.Results["plainText"] = "\"Draft\"";
        hub.Compose([new EmailAddress("tomas@nodo.example")]);
        var model = hub.Panel!;
        _ = hub.SessionFor(model);
        await hub.DiscardAsync(model);
        Assert.Null(hub.Panel);
        var (toast, undo) = Assert.Single(toasts.Shown);
        Assert.Equal("Draft discarded", toast.Message);
        undo!();
        Assert.Same(model, hub.Panel);
        Assert.Equal("<div>Draft</div>", model.BodyHtml);
    }

    [Fact]
    public async Task AFailureOfTheServiceWhileDiscardingBecomesAToastAndNeverEscapes()
    {
        var (hub, toasts, backend, _) = Make();
        backend.DiscardFailure = new GNative.Desktop.Services.AppServicesException(GNative.Desktop.Services.AppServicesErrorKind.UnknownAccount);
        hub.Compose();
        await hub.DiscardAsync(hub.Panel!);
        Assert.True(await WaitAsync(() => toasts.Shown.Count > 0));
        Assert.Equal(GNative.Desktop.Composer.ComposerToastKind.Failure, toasts.Shown[0].Toast.Kind);
        Assert.Null(hub.Panel);
    }

    [Fact]
    public async Task AQuickReplyCanGoOutFromAnAlias()
    {
        var (hub, _, backend, _) = Make();
        var conversation = GNative.Desktop.Tests.Reader.ReaderFixtures.Loaded(GNative.Desktop.Tests.Reader.ReaderFixtures.Content(
            GNative.Desktop.Tests.Reader.ReaderFixtures.Message("m1", hoursAgo: 1)));
        Assert.True(await hub.SendQuickReplyAsync("Thanks", Atelier, conversation, "STUDIO@atelier.example"));
        Assert.Equal("studio@atelier.example", Assert.Single(backend.Sent).From.Email);
        Assert.Equal(Atelier, backend.Sent[0].From.AccountId);
    }

    [Fact]
    public async Task AQuickReplyFromAnUnknownAddressFallsBackToTheAccount()
    {
        var (hub, _, backend, _) = Make();
        var conversation = GNative.Desktop.Tests.Reader.ReaderFixtures.Loaded(GNative.Desktop.Tests.Reader.ReaderFixtures.Content(
            GNative.Desktop.Tests.Reader.ReaderFixtures.Message("m1", hoursAgo: 1)));
        Assert.True(await hub.SendQuickReplyAsync("Thanks", Atelier, conversation, "stranger@example.test"));
        Assert.Equal("lia@atelier.example", Assert.Single(backend.Sent).From.Email);
    }

    private static async Task<bool> WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25);
        }

        return condition();
    }

    [Fact]
    public async Task ABlankMessageIsDiscardedWithoutAToast()
    {
        var (hub, toasts, _, _) = Make();
        hub.Compose();
        await hub.DiscardAsync(hub.Panel!);
        Assert.Empty(toasts.Shown);
        Assert.Null(hub.Panel);
    }

    [Fact]
    public void TheOutboxReportsTheEndOfAQueuedMessage()
    {
        var (hub, toasts, _, _) = Make();
        hub.SendUpdated(99, SendPhase.Sent, Atelier);
        Assert.Empty(toasts.Shown);
    }

    [Fact]
    public async Task TheAiHomeOpensAPanelWithTheWrittenDraft()
    {
        var (hub, _, _, _) = Make();
        hub.OpenAiHome();
        hub.AiHome!.Prompt = "Tell Tomás I'm in";
        await hub.SubmitAiHomeAsync(name => Task.FromResult<EmailAddress?>(new EmailAddress("tomas@nodo.example", name)));
        Assert.Null(hub.AiHome);
        Assert.NotNull(hub.Panel);
        Assert.Equal(["tomas@nodo.example"], hub.Panel.To.Select(a => a.Email));
        Assert.Contains("see you Friday.", hub.Panel.BodyHtml, StringComparison.Ordinal);
        Assert.Equal("lia@atelier.example", hub.Panel.From.Email);
    }

    [Fact]
    public void ParagraphsEscapeAndKeepBlankLines()
    {
        Assert.Equal("<div>a &lt;b&gt;</div><div><br></div><div>c</div>", ComposerHub.Paragraphs("a <b>\n\nc"));
    }
}
