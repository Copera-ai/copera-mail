using GNative.Core.Web;
using GNative.Desktop.Design;
using GNative.Desktop.Reader;
using static GNative.Desktop.Tests.Reader.ReaderFixtures;

namespace GNative.Desktop.Tests.Reader;

public class ConversationPageTests
{
    private static PageContext Context(ConversationDocuments? documents = null, GnTheme theme = GnTheme.Dark) =>
        new(theme, new AccountTint("#5AA2FF", "#1F6FE0"), [], documents ?? new ConversationDocuments());

    private static ConversationViewModel Model() =>
        Loaded(Content(
            Message("m1", hoursAgo: 2, html: "<p>Hello <b>there</b></p><script>alert(1)</script>"),
            Message("m2", Lia, hoursAgo: 1),
            Message("m3", hoursAgo: 0)));

    [Fact]
    public void TheFromMenuListsAliasesAndMarksTheOneChosen()
    {
        var tint = new AccountTint("#5AA2FF", "#1F6FE0");
        var options = new[]
        {
            new ReplyFromOption(Atelier, "Atelier", tint),
            new ReplyFromOption(Atelier, "Studio", tint, "studio@atelier.example"),
        };
        var context = Context() with { FromOptions = options };
        var model = Model();
        var own = ConversationPageBuilder.Build(model, context).Reply!;
        Assert.Equal([true, false], own.From.Select(item => item.Selected));
        model.SelectFrom(Atelier, "studio@atelier.example");
        var alias = ConversationPageBuilder.Build(model, context).Reply!;
        Assert.Equal([false, true], alias.From.Select(item => item.Selected));
        Assert.Equal(options.Select(option => option.Key), alias.From.Select(item => item.Id));
        // An alias that is no longer offered falls back to the account's own address.
        model.SelectFrom(Atelier, "gone@atelier.example");
        Assert.Equal([true, false], ConversationPageBuilder.Build(model, context).Reply!.From.Select(item => item.Selected));
    }

    [Fact]
    public void ABuiltPageHasOneCardAndTheRepliesArea()
    {
        var model = Model();
        var state = ConversationPageBuilder.Build(model, Context());
        Assert.Equal("loaded", state.Phase);
        Assert.Equal("Q1 roadmap", state.Header?.Subject);
        Assert.Equal(3, state.Rows.Count);
        Assert.Single(state.Rows, row => row.Display == "card");
        Assert.NotNull(state.Reply);
    }

    [Fact]
    public void OnlyOpenMessagesGetADocument()
    {
        var model = Model();
        var documents = new ConversationDocuments();
        var state = ConversationPageBuilder.Build(model, Context(documents));
        Assert.Single(state.Rows, row => row.Doc is not null);
        model.ToggleOpen("m1");
        var again = ConversationPageBuilder.Build(model, Context(documents));
        Assert.Equal(2, again.Rows.Count(row => row.Doc is not null));
    }

    [Fact]
    public void TheJsonHasCamelCaseAndNoNulls()
    {
        var json = ConversationPageBuilder.Build(Model(), Context()).ToJson();
        Assert.Contains("\"phase\":\"loaded\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("null", json, StringComparison.Ordinal);
        Assert.Contains("\"--bg-surface\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ThemeVariablesAreHexOnly()
    {
        Assert.All(ConversationPageBuilder.ThemeVars(GnTheme.Light).Values, value => Assert.Matches("^#[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?$", value));
    }

    [Fact]
    public void ThumbnailsAreRasterImagesOnly()
    {
        var png = new ConversationAttachment("a1", "logo.png", 10, "image/png", new byte[] { 1, 2, 3 });
        var svg = new ConversationAttachment("a2", "x.svg", 10, "image/svg+xml", new byte[] { 1, 2, 3 });
        var message = Message("m1") with { Attachments = [png, svg] };
        var model = Loaded(Content(message));
        var attachments = ConversationPageBuilder.Build(model, Context()).Rows[0].Attachments;
        Assert.NotNull(attachments);
        Assert.Single(attachments.Thumbs);
        Assert.StartsWith("data:image/png;base64,", attachments.Thumbs[0].Data, StringComparison.Ordinal);
        Assert.Contains(attachments.Files, file => file.Id == "a2");
    }

    [Fact]
    public void ALoginCodeShowsTheBanner()
    {
        var message = Message("m1") with { LoginCode = "123456" };
        var banner = ConversationPageBuilder.Build(Loaded(Content(message)), Context()).Banner;
        Assert.Equal("code", banner?.Kind);
        Assert.Equal(["123", "456"], banner?.Groups);
    }

    [Fact]
    public void SummaryHighlightsBecomeBoldSegments()
    {
        var segments = ConversationPageBuilder.SplitHighlights("Tomás asks for the \u27E6deck\u27E7 by Friday");
        Assert.Equal([new PageSegment("Tomás asks for the ", false), new PageSegment("deck", true), new PageSegment(" by Friday", false)], segments);
    }

    [Fact]
    public void TheReplyTextIsOmittedWhenThePageAlreadyHasIt()
    {
        var model = Model();
        model.ReplyText = "draft";
        Assert.Null(ConversationPageBuilder.Build(model, Context(), pageReplyText: "draft").Reply?.Text);
        Assert.Equal("draft", ConversationPageBuilder.Build(model, Context(), pageReplyText: "old").Reply?.Text);
    }

    [Fact]
    public void LoadingAndFailedPhases()
    {
        var model = new ConversationViewModel(new GatedProvider(Content()), TimeZoneInfo.Utc, new FixedClock());
        Assert.Equal("none", ConversationPageBuilder.Build(model, Context()).Phase);
        model.Show(Key);
        Assert.Equal("loading", ConversationPageBuilder.Build(model, Context()).Phase);
    }
}

public class ConversationDocumentsTests
{
    private static (ConversationDocuments Documents, ConversationViewModel Model, MessageSlot Slot) Prepared(string html, string? mailbox = null)
    {
        var content = Content(Message("m1", html: html)) with { Mailbox = mailbox ?? "Inbox" };
        var model = Loaded(content);
        var documents = new ConversationDocuments();
        var slot = documents.Prepare(model, content.Messages[0], 0, ConversationPageBuilder.AppearanceFor(GnTheme.Dark));
        return (documents, model, slot);
    }

    [Fact]
    public void AMessageIsServedWithAScriptlessCsp()
    {
        var (documents, _, slot) = Prepared("<p>Hi</p><script>alert(1)</script>");
        var response = documents.Respond(GNScheme.MessageUrl(documents.Generation, slot.Index, slot.Revision));
        Assert.Equal(200, response.Status);
        Assert.Contains("script-src 'none'", response.Headers["Content-Security-Policy"], StringComparison.Ordinal);
        var body = System.Text.Encoding.UTF8.GetString(response.Body.Span);
        Assert.DoesNotContain("<script", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnotherGenerationOrAnUnknownMessageIs404()
    {
        var (documents, _, slot) = Prepared("<p>Hi</p>");
        Assert.Equal(404, documents.Respond(GNScheme.MessageUrl(documents.Generation + 1, slot.Index)).Status);
        Assert.Equal(404, documents.Respond(GNScheme.MessageUrl(documents.Generation, 9)).Status);
        Assert.Equal(404, documents.Respond("https://example.com/").Status);
        var url = GNScheme.MessageUrl(documents.Generation, slot.Index);
        documents.Reset();
        Assert.Equal(404, documents.Respond(url).Status);
    }

    [Fact]
    public void ADocumentIsRebuiltOnlyWhenSomethingItDependsOnChanged()
    {
        var content = Content(Message("m1", html: "<p>Hi</p>"));
        var model = Loaded(content);
        var documents = new ConversationDocuments();
        var dark = ConversationPageBuilder.AppearanceFor(GnTheme.Dark);
        var first = documents.Prepare(model, content.Messages[0], 0, dark);
        Assert.Same(first, documents.Prepare(model, content.Messages[0], 0, dark));
        var light = documents.Prepare(model, content.Messages[0], 0, ConversationPageBuilder.AppearanceFor(GnTheme.Light));
        Assert.NotEqual(first.Revision, light.Revision);
    }

    [Fact]
    public void TheRemoteModeFollowsTheMailbox()
    {
        Assert.Equal(RemoteContent.Blocked, Prepared("<p>x</p>", "Spam").Slot.Remote);
        Assert.Equal(RemoteContent.ImagesAllowed, Prepared("<p>x</p>").Slot.Remote);
    }
}

public class PageEventTests
{
    [Fact]
    public void ParsesTheKnownEvents()
    {
        Assert.IsType<PageEvent.Ready>(PageEvent.Parse("""{"gn":1,"t":"ready"}"""));
        Assert.Equal(new PageEvent.ToggleOpen("m1"), PageEvent.Parse("""{"gn":1,"t":"toggleOpen","id":"m1"}"""));
        Assert.Equal(new PageEvent.Reply("m1", true), PageEvent.Parse("""{"gn":1,"t":"reply","id":"m1","all":true}"""));
        Assert.Equal(new PageEvent.MessageAction("m1", "trash"), PageEvent.Parse("""{"gn":1,"t":"action","id":"m1","action":"trash"}"""));
        Assert.Equal(new PageEvent.ReplyText("hi"), PageEvent.Parse("""{"gn":1,"t":"replyText","text":"hi"}"""));
        Assert.Equal(new PageEvent.Link("https://example.com"), PageEvent.Parse("""{"gn":1,"t":"link","href":"https://example.com"}"""));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"t":"ready"}""")]
    [InlineData("""{"gn":2,"t":"ready"}""")]
    [InlineData("""{"gn":1,"t":"eval","code":"1"}""")]
    [InlineData("""{"gn":1,"t":"toggleOpen"}""")]
    [InlineData("""{"gn":1,"t":"action","id":"m1","action":"rm -rf"}""")]
    [InlineData("""{"gn":1,"t":"key","key":""}""")]
    [InlineData("[1]")]
    public void RejectsEverythingElse(string json) => Assert.Null(PageEvent.Parse(json));

    [Fact]
    public void ARunawayTextIsRejected() =>
        Assert.Null(PageEvent.Parse("{\"gn\":1,\"t\":\"replyText\",\"text\":\"" + new string('a', PageEvent.MaxTextLength + 10) + "\"}"));
}

public class ConversationEventRouterTests
{
    private static (ConversationViewModel Model, ConversationEventRouter Router, List<ConversationIntent> Intents) Setup()
    {
        var model = Loaded(Content(Message("m1"), Message("m2", Lia), Message("m3")));
        var intents = new List<ConversationIntent>();
        model.OnIntent = intents.Add;
        return (model, new ConversationEventRouter(model), intents);
    }

    [Fact]
    public void ALinkGoesThroughTheNavigationPolicy()
    {
        var (_, router, intents) = Setup();
        var opened = new List<string>();
        router.OpenExternal = opened.Add;
        router.Handle(new PageEvent.Link("https://example.com/a"));
        router.Handle(new PageEvent.Link("javascript:alert(1)"));
        router.Handle(new PageEvent.Link("file:///c:/windows/system32/calc.exe"));
        router.Handle(new PageEvent.Link("mailto:ana@example.com"));
        Assert.Equal(["https://example.com/a"], opened);
        Assert.Equal([new ConversationIntent.ComposeTo("mailto:ana@example.com")], intents);
    }

    [Fact]
    public void EventsDriveTheModel()
    {
        var (model, router, _) = Setup();
        router.Handle(new PageEvent.ToggleOpen("m1"));
        Assert.Contains("m1", model.Open);
        router.Handle(new PageEvent.ReplyText("hello"));
        Assert.Equal("hello", model.ReplyText);
        router.Handle(new PageEvent.LoadImages("m3"));
        Assert.Contains("m3", model.ImagesLoaded);
    }

    [Fact]
    public void ForwardedKeysReachTheHost()
    {
        var (_, router, _) = Setup();
        ForwardedKey? seen = null;
        router.ForwardedKey = key => seen = key;
        router.Handle(new PageEvent.Key(new ForwardedKey("f", true, false, false)));
        Assert.Equal(new ForwardedKey("f", true, false, false), seen);
    }
}

public class HostPageTests
{
    [Fact]
    public void TheFramesAreSandboxedWithoutScripts()
    {
        var html = ConversationHostPage.Html("ABC123");
        Assert.Contains("sandbox", ConversationHostScript.Js, StringComparison.Ordinal);
        Assert.Contains("'allow-same-origin'", ConversationHostScript.Js, StringComparison.Ordinal);
        Assert.DoesNotContain("allow-scripts", html, StringComparison.Ordinal);
        Assert.DoesNotContain("allow-top-navigation", html, StringComparison.Ordinal);
        Assert.Contains("<script nonce=\"ABC123\">", html, StringComparison.Ordinal);
    }

    [Fact]
    public void TheHostCspAllowsOnlyOurNonceAndOurFrames()
    {
        var csp = HostSecurity.HostPageCsp("ABC123");
        Assert.Contains("script-src 'nonce-ABC123'", csp, StringComparison.Ordinal);
        Assert.Contains("frame-src x-gn://app", csp, StringComparison.Ordinal);
        Assert.Contains("connect-src 'none'", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-eval", csp, StringComparison.Ordinal);
    }

    [Fact]
    public void TheNonceIsRandomHex()
    {
        var a = ConversationHostPage.NewNonce();
        Assert.Matches("^[0-9A-F]{32}$", a);
        Assert.NotEqual(a, ConversationHostPage.NewNonce());
    }

    [Fact]
    public void TheContrastNetIsEmbeddedAsAFunctionNotEvaluated()
    {
        var html = ConversationHostPage.Html("N");
        Assert.Contains("data-gn-contrast", html, StringComparison.Ordinal);
        Assert.DoesNotContain("new Function", html, StringComparison.Ordinal);
        Assert.DoesNotContain("eval(", html, StringComparison.Ordinal);
    }

    [Fact]
    public void TheHostStylesUseOnlyThemeVariables()
    {
        // No loose colours: every colour of the page is a var(--token) or a transparent/inherit keyword.
        var css = ConversationHostStyles.Css;
        Assert.DoesNotMatch("#[0-9a-fA-F]{3,8}\\b", css);
        Assert.DoesNotContain("rgb(", css, StringComparison.Ordinal);
    }
}
