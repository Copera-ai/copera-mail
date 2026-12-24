using System.Text;
using GNative.Core.Gmail;
using GNative.Core.Gmail.Mapping;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Sync;

namespace GNative.Core.Tests.Sync;

/// <summary>The Gmail DTO to model mapper (Swift: GmailThreadMapper, tested through the search suite there).</summary>
public sealed class GmailThreadMapperTests
{
    private static readonly AccountId Account = new("acc-a");

    private static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static MessagePartBody Body(string text) => new() { Data = B64(text), Size = text.Length };

    private static GmailMessage Sample() => new()
    {
        Id = "m1",
        ThreadId = "t1",
        LabelIds = ["INBOX", "UNREAD"],
        Snippet = "snippet",
        HistoryId = "77",
        InternalDate = 1_700_000_000_000,
        SizeEstimate = 1234,
        Payload = new MessagePart
        {
            MimeType = "multipart/mixed",
            Headers =
            [
                new MessageHeader { Name = "From", Value = "Carol Example <carol@example.test>" },
                new MessageHeader { Name = "To", Value = "alice@example.test, Bob <bob@example.test>" },
                new MessageHeader { Name = "Subject", Value = "Plans" },
                new MessageHeader { Name = "Message-ID", Value = "<abc@example.test>" },
                new MessageHeader { Name = "References", Value = "<a@example.test> <b@example.test>" },
            ],
            Parts =
            [
                new MessagePart { PartId = "0", MimeType = "text/plain", Body = Body("hello plain") },
                new MessagePart { PartId = "1", MimeType = "text/html", Body = Body("<p>hello html</p>") },
                new MessagePart { PartId = "2", MimeType = "application/pdf", Filename = "doc.pdf", Body = new MessagePartBody { AttachmentId = "att-1", Size = 99 } },
            ],
        },
    };

    [Fact]
    public void A_message_maps_headers_labels_and_attachments()
    {
        var message = GmailThreadMapper.MapMessage(Sample(), Account, "fallback");
        Assert.Equal("t1", message.ThreadId);
        Assert.Equal("Plans", message.Subject);
        Assert.Equal(new EmailAddress("carol@example.test", "Carol Example"), message.From);
        Assert.Equal(["alice@example.test", "bob@example.test"], message.To.Select(address => address.Email));
        Assert.Equal(77UL, message.HistoryId);
        Assert.Equal(["INBOX", "UNREAD"], message.LabelIds);
        Assert.Equal(["<a@example.test>", "<b@example.test>"], message.References);
        var attachment = Assert.Single(message.Attachments);
        Assert.Equal("doc.pdf", attachment.Filename);
        Assert.Equal("att-1", attachment.AttachmentId);
    }

    [Fact]
    public void A_missing_thread_id_falls_back_to_the_threads()
    {
        var thread = new GmailThread { Id = "t9", Messages = [new GmailMessage { Id = "m2" }] };
        Assert.Equal("t9", Assert.Single(GmailThreadMapper.Messages(thread, Account)).ThreadId);
    }

    [Fact]
    public void Plain_text_joins_the_text_plain_parts_and_skips_attachments()
    {
        Assert.Equal("hello plain", GmailThreadMapper.PlainText(Sample().Payload));
        Assert.Equal(string.Empty, GmailThreadMapper.PlainText(null));
    }

    [Fact]
    public void Bytes_that_are_not_utf8_never_reach_the_index()
    {
        var part = new MessagePart { MimeType = "text/plain", Body = new MessagePartBody { Data = Convert.ToBase64String([0xFF, 0xFE, 0xFD]).Replace('+', '-').Replace('/', '_') } };
        Assert.Equal(string.Empty, GmailThreadMapper.PlainText(part));
    }

    [Fact]
    public void A_draft_body_prefers_html_and_escapes_plain_text()
    {
        var html = new MessagePart { MimeType = "text/html", Body = Body("<p>hello html</p>") };
        Assert.Equal("<p>hello html</p>", GmailThreadMapper.DraftBody(html));

        // As in the Swift app, the first body part in order wins.
        Assert.Equal("<div>hello plain</div>", GmailThreadMapper.DraftBody(Sample().Payload));
        var plain = new MessagePart { MimeType = "text/plain", Body = Body("a < b\nc") };
        Assert.Equal("<div>a &lt; b<br>c</div>", GmailThreadMapper.DraftBody(plain));
    }

    [Theory]
    [InlineData("123", 123UL)]
    [InlineData("-1", null)]
    [InlineData("x", null)]
    [InlineData(null, null)]
    public void Ids_parse_to_numbers_or_nothing(string? text, ulong? expected) => Assert.Equal(expected, GmailThreadMapper.ParseId(text));
}

/// <summary>The remote search adapter over a real client against the fake.</summary>
public sealed class GmailRemoteThreadSearchTests
{
    [Fact]
    public async Task Listing_returns_thread_ids_and_headers_map_to_a_remote_thread()
    {
        var gmail = new FakeGmail("alice@example.test");
        gmail.AddMessage("t1", "m1", subject: "Found me");
        var search = new GmailRemoteThreadSearch(SyncEnv.MakeClient(gmail), new AccountId("acc-a"));
        Assert.Equal(["t1"], await search.ListThreadIdsAsync("in:inbox", 10, CancellationToken.None));
        var remote = await search.GetThreadHeadersAsync("t1", ["Subject", "From"], CancellationToken.None);
        Assert.Equal("Found me", Assert.Single(remote!.Messages).Subject);
    }

    [Fact]
    public async Task A_thread_that_is_gone_comes_back_as_null()
    {
        var gmail = new FakeGmail("alice@example.test");
        var search = new GmailRemoteThreadSearch(SyncEnv.MakeClient(gmail), new AccountId("acc-a"));
        Assert.Null(await search.GetThreadHeadersAsync("nope", ["Subject"], CancellationToken.None));
    }
}

/// <summary>How errors map to what the UI shows and what the engine does next.</summary>
public sealed class SyncFailureTests
{
    [Fact]
    public void A_timeout_is_transient_and_says_so()
    {
        var failure = SyncFailure.From(SyncException.TimedOut());
        Assert.True(failure.IsTransient);
        Assert.Equal("Timed out. Try again.", failure.Message);
    }

    [Fact]
    public void An_unknown_error_is_permanent_and_its_log_text_carries_only_the_type()
    {
        var error = new InvalidOperationException("mailbox text that must not be logged");
        Assert.False(SyncFailure.From(error).IsTransient);
        Assert.Equal("InvalidOperationException", SyncFailure.LogText(error));
    }

    [Fact]
    public async Task Best_effort_drops_failures_but_not_cancellation()
    {
        Assert.Null(await BestEffort.TryAsync<string>(() => throw new InvalidOperationException("x")));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BestEffort.TryAsync<string>(() => Task.FromCanceled<string>(cts.Token)));
    }
}

/// <summary>What the engine hands the avatar layer.</summary>
public sealed class AvatarQueueTests
{
    private sealed class RecordingIngest : IAvatarIngest
    {
        public List<string> Refreshed { get; } = [];

        public Task<GNative.Core.Avatar.AvatarsUpdated> IngestContactPhotosAsync(IReadOnlyList<GNative.Core.Avatar.ContactPhoto> photos, CancellationToken cancellationToken) =>
            Task.FromResult(GNative.Core.Avatar.AvatarsUpdated.None);

        public Task<GNative.Core.Avatar.AvatarsUpdated> RefreshSendersAsync(IReadOnlyList<string> addresses, CancellationToken cancellationToken)
        {
            lock (Refreshed)
            {
                Refreshed.AddRange(addresses);
            }

            return Task.FromResult(new GNative.Core.Avatar.AvatarsUpdated([.. addresses]));
        }
    }

    [Fact]
    public async Task Stored_senders_are_queued_for_avatar_refresh_and_the_result_is_announced()
    {
        using var store = GNative.Core.Store.MailStore.InMemory();
        var account = new Account(new AccountId("acc-a"), "alice@example.test", "Alice Test");
        await store.SaveAccountAsync(account);
        var gmail = new FakeGmail(account.Email);
        gmail.AddMessage("t1", "m1", from: "Carol@Example.test");
        var ingest = new RecordingIngest();
        await using var sync = new AccountSync(account.Id, SyncEnv.MakeClient(gmail), store, new SyncConfig(), new ManualClock().Clock, ingest);
        var log = new EventLog(sync.Events);
        await sync.SyncNowAsync();
        await sync.DrainAvatarWorkAsync();
        Assert.Contains("carol@example.test", ingest.Refreshed);
        Assert.True(await log.WaitAsync(events => EventLog.HasKind<SyncEventKind.AvatarsChanged>(events)));
    }
}
