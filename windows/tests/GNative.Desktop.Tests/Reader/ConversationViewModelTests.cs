using GNative.Core.Web;
using GNative.Desktop.Reader;
using static GNative.Desktop.Tests.Reader.ReaderFixtures;

namespace GNative.Desktop.Tests.Reader;

public class ConversationViewModelTests
{
    private static ConversationContent Thread(int count = 3) =>
        Content([.. Enumerable.Range(1, count).Select(i => Message("m" + i, i % 2 == 0 ? Lia : Tomas, hoursAgo: count - i))]);

    [Fact]
    public async Task LoadsAndOpensTheLastMessage()
    {
        var gate = new GatedProvider(Thread());
        var model = new ConversationViewModel(gate, TimeZoneInfo.Utc, new FixedClock());
        Assert.IsType<ConversationPhase.None>(model.Phase);
        model.Show(Key);
        Assert.IsType<ConversationPhase.Loading>(model.Phase);
        gate.Release();
        await model.LoadTask;
        Assert.IsType<ConversationPhase.Loaded>(model.Phase);
        Assert.Equal(["m3"], model.Open);
    }

    [Fact]
    public async Task AFailedLoadCanBeRetried()
    {
        var provider = new FixtureProvider(Thread()) { Fail = true };
        var model = new ConversationViewModel(provider, TimeZoneInfo.Utc, new FixedClock());
        model.Show(Key);
        await model.LoadTask;
        Assert.IsType<ConversationPhase.Failed>(model.Phase);
        provider.Fail = false;
        model.RetryLoad();
        await model.LoadTask;
        Assert.IsType<ConversationPhase.Loaded>(model.Phase);
    }

    [Fact]
    public void ShowingTheSameConversationDoesNotReload()
    {
        var provider = new FixtureProvider(Thread());
        var model = Loaded(Thread(), provider);
        model.Show(Key);
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public void TogglesOpenDetailsAndQuote()
    {
        var model = Loaded(Thread());
        model.ToggleOpen("m1");
        Assert.Contains("m1", model.Open);
        model.ToggleOpen("m1");
        Assert.DoesNotContain("m1", model.Open);
        model.ToggleDetails("m3");
        Assert.Contains("m3", model.DetailsOpen);
        model.ToggleQuote("m3");
        Assert.Contains("m3", model.QuoteOpen);
    }

    [Fact]
    public void ALongThreadHidesTheMiddle()
    {
        var model = Loaded(Thread(8));
        Assert.Equal(1 + 1 + 3, model.Entries.Count);
        model.ExpandEarlier();
        Assert.Equal(8, model.Entries.Count);
    }

    [Fact]
    public void RemoteImagesLoadUnlessInSpamOrPrevented()
    {
        var model = Loaded(Thread());
        Assert.Equal(RemoteContent.ImagesAllowed, model.RemoteContentFor("m1"));
        model.ReadingPreferences = () => new ReadingOptions(PreventRemoteImages: true);
        Assert.Equal(RemoteContent.Blocked, model.RemoteContentFor("m1"));
        model.LoadImages("m1");
        Assert.Equal(RemoteContent.ImagesAllowed, model.RemoteContentFor("m1"));
        // The sender is trusted from now on, in other messages too.
        Assert.Equal(RemoteContent.ImagesAllowed, model.RemoteContentFor("m3"));
        Assert.Contains("tomas@nodo.example", model.TrustedSenders);
    }

    [Fact]
    public void SpamBlocksRemoteImages()
    {
        var spam = Thread() with { Mailbox = "Spam" };
        var model = Loaded(spam);
        Assert.Equal(RemoteContent.Blocked, model.RemoteContentFor("m1"));
    }

    [Fact]
    public async Task TrustedSendersSurviveARestart()
    {
        var store = new MemoryTrustedSenderStore();
        var first = new ConversationViewModel(new FixtureProvider(Thread()), TimeZoneInfo.Utc, new FixedClock(), store);
        await first.LoadAsync(Key);
        first.LoadImages("m1");
        var second = new ConversationViewModel(new FixtureProvider(Thread()), TimeZoneInfo.Utc, new FixedClock(), store);
        Assert.Contains("tomas@nodo.example", second.TrustedSenders);
    }

    [Fact]
    public async Task RepliesAreIntentsAndDraftsAreKeptPerConversation()
    {
        var model = Loaded(Thread());
        ConversationIntent? seen = null;
        model.OnIntent = intent => seen = intent;
        model.Reply("m3", all: true);
        Assert.Equal(new ConversationIntent.ReplyAll(Key, "m3"), seen);
        model.ReplyText = "Thanks";
        model.Show(new GNative.Core.Mail.ThreadKey(Atelier, "other"));
        await model.LoadTask;
        Assert.Equal(string.Empty, model.ReplyText);
        model.Show(Key);
        await model.LoadTask;
        Assert.Equal("Thanks", model.ReplyText);
    }

    [Fact]
    public void AReplyCanBeSentFromAnAliasAndTheChoiceIsForgottenOnTheNextConversation()
    {
        var model = Loaded(Thread());
        ConversationIntent? seen = null;
        model.OnIntent = intent => seen = intent;
        model.SelectFrom(Atelier, "studio@atelier.example");
        model.ReplyText = "On it";
        model.SendReply();
        Assert.Equal(new ConversationIntent.SendReply(Key, "On it", Atelier, "studio@atelier.example"), seen);
        Assert.Equal("studio@atelier.example", model.FromAddress);
        model.SelectFrom(Atelier, null);
        Assert.Null(model.FromAddress);
    }

    [Fact]
    public void AFromKeyRoundTripsAndPicksTheRightEntry()
    {
        var tint = new GNative.Desktop.Design.AccountTint("#5AA2FF", "#1F6FE0");
        var own = new ReplyFromOption(Atelier, "Atelier", tint);
        var alias = new ReplyFromOption(Atelier, "Studio <studio@atelier.example>", tint, "Studio@Atelier.example");
        Assert.NotEqual(own.Key, alias.Key);
        Assert.Equal((Atelier, (string?)null), ReplyFromOption.ParseKey(own.Key));
        Assert.Equal((Atelier, (string?)"studio@atelier.example"), ReplyFromOption.ParseKey(alias.Key));
        Assert.True(alias.Matches(Atelier, "STUDIO@atelier.example"));
        Assert.False(alias.Matches(Atelier, null));
        Assert.True(own.Matches(Atelier, null));
    }

    [Fact]
    public void SendingAndItsOutcome()
    {
        var model = Loaded(Thread());
        ConversationIntent? seen = null;
        model.OnIntent = intent => seen = intent;
        model.SendReply();
        Assert.Null(seen);
        model.ReplyText = "On it";
        model.SendReply();
        Assert.Equal(new ConversationIntent.SendReply(Key, "On it", Atelier), seen);
        Assert.Equal(ReplyProgress.Sending, model.Progress);
        model.ReplyDidFinish(success: false);
        Assert.Equal(ReplyProgress.Failed, model.Progress);
        Assert.Equal("On it", model.ReplyText);
        model.ReplyDidFinish(success: true);
        Assert.Equal(string.Empty, model.ReplyText);
    }

    [Fact]
    public void ZoomStaysInRange()
    {
        var model = Loaded(Thread());
        for (var i = 0; i < 30; i++)
        {
            model.ZoomIn();
        }

        Assert.Equal(2, model.Zoom);
        for (var i = 0; i < 30; i++)
        {
            model.ZoomOut();
        }

        Assert.Equal(0.6, model.Zoom);
        model.ResetZoom();
        Assert.Equal(1, model.Zoom);
    }

    private sealed class Finder(params string[] hits) : IBodyFinder
    {
        public List<string> Asked { get; } = [];

        public Task<bool> FindAsync(string messageId, string text, bool backwards, bool wraps)
        {
            Asked.Add(messageId);
            return Task.FromResult(hits.Contains(messageId));
        }
    }

    [Fact]
    public async Task FindWalksTheOpenMessagesAndReportsAMiss()
    {
        var model = Loaded(Thread());
        model.ToggleOpen("m1");
        model.RegisterBody("m1");
        model.RegisterBody("m3");
        model.ToggleFind();
        model.FindText = "deck";
        var finder = new Finder("m3");
        await model.FindNextAsync(finder);
        Assert.False(model.FindMiss);
        Assert.Equal(["m1", "m3"], finder.Asked);

        var none = new Finder();
        await model.FindNextAsync(none);
        Assert.True(model.FindMiss);
        model.ToggleFind();
        Assert.False(model.FindMiss);
    }

    [Fact]
    public void ToggleLookFlipsTheDarkModeOfOneMessage()
    {
        var model = Loaded(Thread());
        Assert.Equal(MessageDarkMode.Automatic, model.DarkModeFor("m1"));
        model.ToggleLook("m1");
        Assert.Equal(MessageDarkMode.AlwaysLight, model.DarkModeFor("m1"));
        Assert.Equal(MessageDarkMode.Automatic, model.DarkModeFor("m3"));
    }
}
