using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Tests.Sync;
using GNative.Core.Web;
using GNative.Desktop.Composer;
using GNative.Desktop.Services;
using ComposerSendPhase = GNative.Desktop.Composer.SendPhase;
using CoreSendPhase = GNative.Core.Sync.SendPhase;

namespace GNative.Desktop.Tests.Services;

/// <summary>Ported from LiveConversationProviderTests, ComposerSendingTests and the AI compose service tests (GNAppCore, app target).</summary>
public class ReaderServicesTests
{
    [Fact]
    public async Task TheProviderBuildsTheConversationFromTheStore()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 1);
        Assert.True(await rig.InboxHasAsync(1));
        var provider = new LiveConversationProvider(rig.Services);
        var content = await provider.GetConversationAsync(new ThreadKey(rig.Id, rig.ThreadOf(0)), CancellationToken.None);
        Assert.Equal("Subject 0", content.Subject);
        Assert.Equal("Inbox", content.Mailbox);
        Assert.Equal(rig.Account.Email, content.MeEmail);
        var message = Assert.Single(content.Messages);
        Assert.Equal("carol@example.test", message.Sender.Email);
        Assert.False(message.Sender.IsMe);
        Assert.True(message.IsUnread);
        Assert.Contains("fictitious sender", message.PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AThreadWhoseNewestMessageIsLocalOpensWithoutWaitingForTheNetwork()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 1, prefetch: false);
        var (oldest, newest, key) = await TwoMessageThreadAsync(rig);
        rig.Gmail.BodyDelay = TimeSpan.FromSeconds(2);
        using var provider = new LiveConversationProvider(rig.Services);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var content = await provider.GetConversationAsync(key, CancellationToken.None);
        clock.Stop();

        Assert.True(clock.Elapsed < TimeSpan.FromMilliseconds(1000), $"opened in {clock.ElapsedMilliseconds} ms");
        var older = content.Messages.Single(message => message.Id == FakeGmailServer.Hex(oldest));
        var latest = content.Messages.Single(message => message.Id == FakeGmailServer.Hex(newest));
        Assert.True(older.IsLoadingBody);
        Assert.False(latest.IsLoadingBody);
        Assert.Contains("fictitious sender", latest.PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OlderBodiesFillInAfterwardsThroughTheRefreshEvent()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 1, prefetch: false);
        var (oldest, _, key) = await TwoMessageThreadAsync(rig);
        using var provider = new LiveConversationProvider(rig.Services);
        var refreshed = new TaskCompletionSource<ConversationContent>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.ContentRefreshed += content => refreshed.TrySetResult(content);

        _ = await provider.GetConversationAsync(key, CancellationToken.None);
        var done = await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.All(done.Messages, message => Assert.False(message.IsLoadingBody));
        Assert.Contains("fictitious sender", done.Messages.Single(message => message.Id == FakeGmailServer.Hex(oldest)).PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheReaderSwapsTheRefreshedContentInPlaceKeepingItsState()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 1, prefetch: false);
        var (_, newest, key) = await TwoMessageThreadAsync(rig);
        using var provider = new LiveConversationProvider(rig.Services);
        using var model = new GNative.Desktop.Reader.ConversationViewModel(provider);
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.ContentRefreshed += _ => refreshed.TrySetResult();

        await model.LoadAsync(key);
        var open = model.Open.ToHashSet(StringComparer.Ordinal);
        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await ServiceRig.UntilAsync(() => Task.FromResult(model.Content is { } shown && shown.Messages.All(message => !message.IsLoadingBody)));

        Assert.Equal(FakeGmailServer.Hex(newest), Assert.Single(open));
        Assert.Equal(open, model.Open.ToHashSet(StringComparer.Ordinal));
        Assert.IsType<GNative.Desktop.Reader.ConversationPhase.Loaded>(model.Phase);
    }

    /// <summary>A two-message thread; only the newest message's body is stored (what a thread opened from a fresh arrival looks like).</summary>
    private static async Task<(ulong Oldest, ulong Newest, ThreadKey Key)> TwoMessageThreadAsync(ServiceRig rig)
    {
        // The older message is not an Inbox arrival, so the sync leaves it headers-only.
        var oldest = rig.Gmail.Add("Plan", inbox: false, ageSeconds: 500);
        var newest = rig.Gmail.Add("Re: Plan", thread: oldest, ageSeconds: 100);
        _ = await rig.Services.Sync(rig.Id)!.SyncNowAsync();
        var thread = FakeGmailServer.Hex(oldest);
        await rig.Store.StoreBodyAsync(rig.Id, FakeGmailServer.Hex(newest), GNative.Core.Model.BodyFormat.Full, rig.Gmail.RawOf(newest));
        return (oldest, newest, new ThreadKey(rig.Id, thread));
    }

    [Fact]
    public async Task AConversationNotInTheStoreFailsSoTheReaderCanOfferTryAgain()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        var provider = new LiveConversationProvider(rig.Services);
        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetConversationAsync(new ThreadKey(rig.Id, "missing"), CancellationToken.None));
    }

    [Theory]
    [InlineData("TRASH,INBOX", "Trash")]
    [InlineData("SPAM", "Spam")]
    [InlineData("INBOX", "Inbox")]
    [InlineData("DRAFT", "Drafts")]
    [InlineData("SENT", "Sent")]
    [InlineData("", "All Mail")]
    public void TheMailboxNameFollowsTheLabels(string labels, string expected) =>
        Assert.Equal(expected, LiveConversationProvider.MailboxName(labels.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal)));

    [Fact]
    public void TheOwnAddressIsMeWhateverItsCase()
    {
        Assert.True(LiveConversationProvider.Participant(new EmailAddress("Alice@Example.test", "Alice"), "alice@example.test").IsMe);
        Assert.False(LiveConversationProvider.Participant(new EmailAddress("bob@example.test"), "alice@example.test").IsMe);
        Assert.Equal(string.Empty, LiveConversationProvider.Participant(null, "alice@example.test").Email);
    }

    [Fact]
    public async Task SendingQueuesTheMessageAndUndoTakesItBack()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        var backend = new LiveComposerBackend(rig.Services);
        var sender = new ComposerSender(rig.Id, rig.Account.Name, rig.Account.Name, rig.Account.Email);
        var draft = new OutgoingDraft
        {
            DraftId = Guid.NewGuid(),
            From = sender,
            To = [new EmailAddress("bob@example.test", "Bob Test")],
            Subject = "Lunch",
            Html = "<p>Noon works.</p>",
            PlainText = "Noon works.",
        };
        var ticket = await backend.SendAsync(draft, TimeSpan.FromMinutes(5));
        Assert.Equal(rig.Id, ticket.AccountId);
        Assert.True(await backend.CancelAsync(ticket));
        Assert.Empty(rig.Submitter.Sent);
    }

    [Fact]
    public async Task SendingWithNoUndoWindowGoesOutThroughSmtp()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        var backend = new LiveComposerBackend(rig.Services);
        var draft = new OutgoingDraft
        {
            DraftId = Guid.NewGuid(),
            From = new ComposerSender(rig.Id, rig.Account.Name, rig.Account.Name, rig.Account.Email),
            To = [new EmailAddress("bob@example.test")],
            Subject = "Lunch",
            Html = "<p>Noon works.</p>",
            PlainText = "Noon works.",
        };
        _ = await backend.SendAsync(draft, TimeSpan.Zero);
        Assert.True(await ServiceRig.UntilAsync(() => Task.FromResult(rig.Submitter.Sent.Count == 1)));
    }

    [Fact]
    public async Task ADraftIsSavedUnderItsGuidAndDiscardedLocally()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        var backend = new LiveComposerBackend(rig.Services);
        var id = Guid.NewGuid();
        var draft = new OutgoingDraft
        {
            DraftId = id,
            From = new ComposerSender(rig.Id, rig.Account.Name, rig.Account.Name, rig.Account.Email),
            Subject = "Plans",
            Html = "<p>Later.</p>",
        };
        await backend.SaveAsync(draft);
        Assert.NotNull(await rig.Store.GetDraftAsync(rig.Id, LiveComposerBackend.DraftIdOf(id)));
        await backend.DiscardAsync(id, rig.Id);
        Assert.True(await ServiceRig.UntilAsync(async () => await rig.Store.GetDraftAsync(rig.Id, LiveComposerBackend.DraftIdOf(id)) is null or { IsDiscarded: true }));
    }

    [Fact]
    public void TheOutboxPhasesMapOneToOne()
    {
        Assert.Equal(ComposerSendPhase.Pending, SendPhaseMap.Of(new CoreSendPhase.Pending(DateTimeOffset.UtcNow)));
        Assert.Equal(ComposerSendPhase.Sending, SendPhaseMap.Of(new CoreSendPhase.Sending()));
        Assert.Equal(ComposerSendPhase.Waiting, SendPhaseMap.Of(new CoreSendPhase.Waiting(DateTimeOffset.UtcNow)));
        Assert.Equal(ComposerSendPhase.Sent, SendPhaseMap.Of(new CoreSendPhase.Sent("m", "t", false)));
        Assert.Equal(ComposerSendPhase.Failed, SendPhaseMap.Of(new CoreSendPhase.Failed("no", true)));
        Assert.Equal(ComposerSendPhase.Cancelled, SendPhaseMap.Of(new CoreSendPhase.Cancelled()));
    }

    [Theory]
    [InlineData("Write to Tomás about the invoice", "Tomás")]
    [InlineData("email for Ana the numbers", "Ana")]
    [InlineData("ask para Luísa", "Luísa")]
    [InlineData("write about the invoice", null)]
    [InlineData("to bob", null)]
    public void TheRecipientNameIsTheCapitalisedWordAfterToOrFor(string prompt, string? expected) =>
        Assert.Equal(expected, LiveAiCompose.RecipientName(prompt));

    [Fact]
    public async Task WithAiOffNothingIsConfiguredAndNothingIsSent()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        var requests = new CountingHandler();
        var ai = new LiveAiCompose(rig.Preferences, new GNative.Core.AI.InMemoryApiKeyStore(), new GNative.Core.AI.AgentSearch(), new HttpClient(requests));
        Assert.Equal(AiAvailability.NotConfigured, await ai.AvailabilityAsync());
        Assert.Empty(await ai.SuggestionsAsync("thread text", []));
        var outcome = await ai.SummaryAsync("thread text", _ => { });
        Assert.True(outcome.NotConfigured);
        Assert.Empty(requests.Seen);
    }

    [Theory]
    [InlineData("report.pdf", "report.pdf")]
    [InlineData("..\\..\\evil.txt", "evil.txt")]
    [InlineData("a/b/c.png", "c.png")]
    [InlineData("bad:name?.txt", "bad_name_.txt")]
    [InlineData("...", "attachment")]
    [InlineData("", "attachment")]
    public void AnAttachmentNameNeverLeavesItsFolder(string name, string expected) => Assert.Equal(expected, AttachmentFiles.SafeName(name));

    [Theory]
    [InlineData("setup.EXE", true)]
    [InlineData("run.ps1", true)]
    [InlineData("shortcut.lnk", true)]
    [InlineData("photo.png", false)]
    [InlineData("notes.pdf", false)]
    public void ProgramsAndScriptsAreNeverOpenedFromTheReader(string name, bool risky) => Assert.Equal(risky, AttachmentFiles.IsRisky(name));

    [Fact]
    public void ASavedAttachmentNeverOverwritesAFile()
    {
        var folder = Path.Combine(Path.GetTempPath(), "copera-mail-test-" + Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(folder);
        try
        {
            var first = AttachmentFiles.UniquePath(folder, "a.txt");
            File.WriteAllText(first, "x");
            Assert.EndsWith("a (2).txt", AttachmentFiles.UniquePath(folder, "a.txt"), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void TheTrustedSendersSurviveARestartAndABadFileIsEmpty()
    {
        var path = Path.Combine(Path.GetTempPath(), "copera-mail-test-" + Guid.NewGuid().ToString("N"), "trusted.json");
        try
        {
            var store = new FileTrustedSenderStore(path);
            Assert.Empty(store.Load());
            store.Save(["b@example.test", "a@example.test"]);
            Assert.Equal(["a@example.test", "b@example.test"], new FileTrustedSenderStore(path).Load());
            File.WriteAllText(path, "not json");
            Assert.Empty(store.Load());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void TheThreadTextKeepsTheEndOfALongConversationAndSkipsDrafts()
    {
        static ConversationMessage Message(string id, string text, bool draft = false) => new()
        {
            Id = id,
            Sender = new ConversationParticipant("Carol Test", "carol@example.test"),
            Date = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero),
            PlainText = text,
            IsDraft = draft,
        };

        var content = new ConversationContent
        {
            Key = new ThreadKey(new AccountId("a"), "t"),
            Subject = "Plans",
            AccountName = "Alice",
            Messages = [Message("1", new string('x', ThreadText.MaxCharacters)), Message("2", "the last words"), Message("3", "unsent draft", draft: true)],
        };
        var text = ThreadText.Of(content);
        Assert.Equal(ThreadText.MaxCharacters, text.Length);
        Assert.EndsWith("the last words\r\n", text.Replace("\n", "\r\n", StringComparison.Ordinal).Replace("\r\r\n", "\r\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain("unsent draft", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OneClickUnsubscribeNeedsHttpsAndPostsTheFixedBody()
    {
        var seen = new List<(HttpMethod Method, string Body)>();
        using var http = new HttpClient(new StubHandler(async request =>
        {
            seen.Add((request.Method, request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync()));
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        }));
        Assert.False(await OneClickUnsubscribe.PostAsync(http, new Uri("http://lists.example.test/u")));
        Assert.Empty(seen);
        Assert.True(await OneClickUnsubscribe.PostAsync(http, new Uri("https://lists.example.test/u")));
        var (method, body) = Assert.Single(seen);
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("List-Unsubscribe=One-Click", body);
    }

    [Fact]
    public async Task TheContactsSuggestAcrossAccountsBestFirst()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        var contacts = new LiveContacts(rig.Services);
        Assert.Empty(await contacts.SuggestionsAsync("zzz", 5));
        var senders = await LiveContacts.SendersAsync(rig.Services);
        var own = Assert.Single(senders);
        Assert.Equal(rig.Account.Email, own.Email);
        Assert.False(own.IsAlias);
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add(request);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => reply(request);
    }
}
