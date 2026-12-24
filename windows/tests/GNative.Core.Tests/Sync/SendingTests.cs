using GNative.Core.Mail;
using GNative.Core.Mime;
using GNative.Core.Model;
using GNative.Core.Sync;

namespace GNative.Core.Tests.Sync;

/// <summary>Ports SendingTests.swift: SendingTests.</summary>
public sealed class SendingTests
{
    internal static OutgoingMessage Outgoing(string subject = "Hi there", string to = "bob@example.test") =>
        new(new Mailbox("Alice Test", "alice@example.test")) { To = [new Mailbox(to)], Subject = subject, Html = "<p>Hello</p>" };

    private static async Task<SyncEnv> SyncedAsync()
    {
        var env = await SyncEnv.CreateAsync();
        env.Seed(2);
        await env.Sync.SyncNowAsync();
        return env;
    }

    [Fact]
    public async Task A_send_waits_out_the_undo_window_then_goes_with_the_send_id_header()
    {
        await using var env = await SyncedAsync();
        var queued = await env.Sync.SendAsync(Outgoing(), undoDelay: TimeSpan.FromSeconds(10));
        env.Clock.Advance(5);
        await env.Sync.SyncNowAsync();
        Assert.Empty(env.Gmail.With(s => s.SentRaw.ToList()));
        env.Clock.Advance(6);
        await env.Sync.SyncNowAsync();
        var raw = env.Gmail.With(s => s.SentRaw[0]);
        Assert.Contains($"X-Gnative-Send-Id: {queued.Token}", raw, StringComparison.Ordinal);
        Assert.Contains("Subject: Hi there", raw, StringComparison.Ordinal);
        Assert.Equal(OutboxState.Sent, (await env.Store.GetSendAsync(queued.Id))?.State);
        var sends = await env.Log.SendsAsync();
        var phases = sends.Select(send => send.Phase).ToList();
        Assert.Contains(phases, phase => phase is SendPhase.Pending);
        Assert.Contains(phases, phase => phase is SendPhase.Sending);
        Assert.Contains(phases, phase => phase is SendPhase.Sent { Late: false });
        Assert.All(sends, send => Assert.Equal(queued.Id, send.SendId));
    }

    [Fact]
    public async Task The_sent_message_enters_the_store_and_the_recipients_are_remembered()
    {
        await using var env = await SyncedAsync();
        var queued = await env.Sync.SendAsync(Outgoing(), undoDelay: TimeSpan.Zero);
        await env.Sync.SyncNowAsync();
        var sent = (await env.Store.GetSendAsync(queued.Id))!;
        Assert.NotNull(await env.Store.GetThreadAsync(env.Id, sent.SentThreadId!));
        Assert.Equal(["bob@example.test"], (await env.Store.GetSuggestionsAsync(env.Id, "bob")).Select(hit => hit.Email));
    }

    [Fact]
    public async Task Undo_send_inside_the_window_sends_nothing()
    {
        await using var env = await SyncedAsync();
        var queued = await env.Sync.SendAsync(Outgoing(), undoDelay: TimeSpan.FromSeconds(10));
        Assert.True(await env.Sync.CancelSendAsync(queued.Id));
        env.Clock.Advance(20);
        await env.Sync.SyncNowAsync();
        Assert.Empty(env.Gmail.With(s => s.SentRaw.ToList()));
        Assert.IsType<SendPhase.Cancelled>((await env.Log.SendsAsync())[^1].Phase);
        Assert.False(await env.Sync.CancelSendAsync(queued.Id));
    }

    [Fact]
    public async Task Undo_send_after_the_send_is_too_late()
    {
        await using var env = await SyncedAsync();
        var queued = await env.Sync.SendAsync(Outgoing(), undoDelay: TimeSpan.Zero);
        await env.Sync.SyncNowAsync();
        Assert.False(await env.Sync.CancelSendAsync(queued.Id));
    }

    [Fact]
    public async Task Offline_the_message_waits_in_the_queue_and_goes_out_on_reconnect()
    {
        await using var env = await SyncedAsync();
        var queued = await env.Sync.SendAsync(Outgoing(), undoDelay: TimeSpan.Zero);
        env.Gmail.With(s => s.Offline = true);
        await env.Sync.SyncNowAsync();
        var waiting = (await env.Store.GetSendAsync(queued.Id))!;
        Assert.Equal(OutboxState.Pending, waiting.State);
        Assert.Equal(0, waiting.Attempts);
        Assert.Contains(await env.Log.SendsAsync(), send => send.Phase is SendPhase.Waiting);
        env.Gmail.With(s => s.Offline = false);
        env.Clock.Advance(10);
        await env.Sync.SyncNowAsync();
        Assert.Equal(1, env.Gmail.With(s => s.SentRaw.Count));
        Assert.Equal(OutboxState.Sent, (await env.Store.GetSendAsync(queued.Id))?.State);
    }

    [Fact]
    public async Task An_ambiguous_failure_is_resolved_in_sent_instead_of_sending_twice()
    {
        await using var env = await SyncedAsync();
        env.Gmail.With(s => s.SendMode = FakeSendMode.CreateButFail500);
        var queued = await env.Sync.SendAsync(Outgoing(), undoDelay: TimeSpan.Zero);
        await env.Sync.SyncNowAsync();
        var afterFailure = (await env.Store.GetSendAsync(queued.Id))!;
        Assert.True(afterFailure.State == OutboxState.Pending && afterFailure.IsUncertain);
        env.Gmail.With(s => s.SendMode = FakeSendMode.Normal);
        env.Clock.Advance(60);
        await env.Sync.SyncNowAsync();
        Assert.Equal(1, env.Gmail.With(s => s.SentRaw.Count));
        Assert.Equal(OutboxState.Sent, (await env.Store.GetSendAsync(queued.Id))?.State);
    }

    [Fact]
    public async Task A_send_refused_for_good_fails_without_retrying()
    {
        await using var env = await SyncedAsync();
        env.Gmail.FailNext("/messages/send", 400);
        var queued = await env.Sync.SendAsync(Outgoing(), undoDelay: TimeSpan.Zero);
        await env.Sync.SyncNowAsync();
        Assert.Equal(OutboxState.Failed, (await env.Store.GetSendAsync(queued.Id))?.State);
        Assert.Equal(new SendPhase.Failed("users.messages.send: HTTP 400", false), (await env.Log.SendsAsync())[^1].Phase);
        env.Clock.Advance(600);
        await env.Sync.SyncNowAsync();
        Assert.Empty(env.Gmail.With(s => s.SentRaw.ToList()));
    }

    [Fact]
    public async Task A_failed_send_can_be_reopened_with_send_now()
    {
        await using var env = await SyncedAsync();
        env.Gmail.FailNext("/messages/send", 400);
        var queued = await env.Sync.SendAsync(Outgoing(), undoDelay: TimeSpan.Zero);
        await env.Sync.SyncNowAsync();
        await env.Sync.SendNowAsync(queued.Id);
        await env.Sync.SyncNowAsync();
        Assert.Equal(OutboxState.Sent, (await env.Store.GetSendAsync(queued.Id))?.State);
    }

    [Fact]
    public async Task A_scheduled_send_keeps_the_header_and_goes_out_at_the_time()
    {
        await using var env = await SyncedAsync();
        var at = env.Clock.Now.AddSeconds(3_600);
        var queued = await env.Sync.ScheduleAsync(Outgoing("Later"), "draft-1", at);
        Assert.Equal(queued.Id, (await env.Store.GetScheduledSendsAsync(env.Id))[0].SendId);
        env.Clock.Advance(3_000);
        await env.Sync.SyncNowAsync();
        Assert.Empty(env.Gmail.With(s => s.SentRaw.ToList()));
        env.Clock.Advance(601);
        await env.Sync.SyncNowAsync();
        var raw = env.Gmail.With(s => s.SentRaw[0]);
        Assert.Contains($"X-Gnative-Send-At: {at.ToUnixTimeMilliseconds()}", raw, StringComparison.Ordinal);
        Assert.Empty(await env.Store.GetScheduledSendsAsync(env.Id));
        var thread = (await env.Store.GetSendAsync(queued.Id))!.SentThreadId!;
        var expected = new SendPhase.Sent($"sent-{env.Gmail.With(s => s.Counter)}", thread, false);
        Assert.Equal(expected, (await env.Log.SendsAsync())[^1].Phase);
    }

    [Fact]
    public async Task A_scheduled_send_that_missed_its_time_goes_out_late()
    {
        await using var env = await SyncedAsync();
        await env.Sync.ScheduleAsync(Outgoing("Late one"), "draft-2", env.Clock.Now.AddSeconds(600));
        env.Clock.Advance(7_200);
        await env.Sync.SyncNowAsync();
        Assert.Equal(1, env.Gmail.With(s => s.SentRaw.Count));
        Assert.Contains(await env.Log.SendsAsync(), send => send.Phase is SendPhase.Sent { Late: true });
    }

    [Fact]
    public async Task A_send_survives_a_restart()
    {
        await using var env = await SyncedAsync();
        var queued = await env.Sync.SendAsync(Outgoing(), undoDelay: TimeSpan.FromSeconds(10));
        await using var second = await SyncEnv.CreateAsync("acc-a", store: env.Store);
        second.Clock.Advance(20);
        await second.Sync.SyncNowAsync();
        Assert.Equal(1, second.Gmail.With(s => s.SentRaw.Count));
        Assert.Empty(env.Gmail.With(s => s.SentRaw.ToList()));
        Assert.Equal(OutboxState.Sent, (await env.Store.GetSendAsync(queued.Id))?.State);
    }
}

/// <summary>Ports SendingTests.swift: DraftTests.</summary>
public sealed class DraftTests
{
    private const string QuoteOnly = "<div><br></div><div class=\"gmail_quote\"><div class=\"gmail_attr\">On Mon, Bob wrote:<br></div>"
        + "<blockquote class=\"gmail_quote\">Original text</blockquote></div>";

    private static readonly ValueList<EmailAddress> Bob = [new EmailAddress("bob@example.test")];

    private static async Task<SyncEnv> SyncedAsync()
    {
        var env = await SyncEnv.CreateAsync();
        env.Seed(1);
        await env.Sync.SyncNowAsync();
        return env;
    }

    private static Draft DraftOf(SyncEnv env, string subject = "Draft one") => new(env.Id, "d1", subject: subject, to: Bob, bodyHtml: "<p>text</p>");

    [Fact]
    public async Task Saving_shows_locally_then_creates_and_updates_the_remote_draft()
    {
        await using var env = await SyncedAsync();
        await env.Sync.SaveDraftAsync(DraftOf(env));
        Assert.Single(await env.Store.GetDraftsAsync(env.Id));
        await env.Sync.SyncNowAsync();
        var stored = (await env.Store.GetDraftAsync(env.Id, "d1"))!;
        var remote = stored.RemoteId!;
        Assert.Equal(DraftSyncState.Synced, stored.SyncState);
        Assert.True(env.Gmail.With(s => s.Drafts.ContainsKey(remote)));
        await env.Sync.SaveDraftAsync(DraftOf(env, "Edited"));
        await env.Sync.SyncNowAsync();
        Assert.Equal(1, env.Gmail.With(s => s.Drafts.Count));
        Assert.Equal(remote, (await env.Store.GetDraftAsync(env.Id, "d1"))?.RemoteId);
    }

    [Fact]
    public async Task A_reply_with_only_the_quote_is_never_uploaded()
    {
        await using var env = await SyncedAsync();
        await env.Sync.SaveDraftAsync(new Draft(env.Id, "r1", subject: "Re: Hi", to: Bob, bodyHtml: QuoteOnly));
        await env.Sync.SyncNowAsync();
        Assert.Empty(env.Gmail.With(s => s.Drafts.ToList()));
        Assert.Null(await env.Store.GetDraftAsync(env.Id, "r1"));
    }

    [Fact]
    public async Task A_reply_with_text_is_uploaded_and_emptying_it_deletes_the_remote_copy()
    {
        await using var env = await SyncedAsync();
        await env.Sync.SaveDraftAsync(new Draft(env.Id, "r1", subject: "Re: Hi", to: Bob, bodyHtml: "<div>Sounds good</div>" + QuoteOnly));
        await env.Sync.SyncNowAsync();
        Assert.Equal(1, env.Gmail.With(s => s.Drafts.Count));
        await env.Sync.SaveDraftAsync(new Draft(env.Id, "r1", subject: "Re: Hi", to: Bob, bodyHtml: QuoteOnly));
        env.Clock.Advance(1);
        await env.Sync.SyncNowAsync();
        Assert.Empty(env.Gmail.With(s => s.Drafts.ToList()));
        Assert.Null(await env.Store.GetDraftAsync(env.Id, "r1"));
    }

    [Fact]
    public async Task A_blank_new_draft_is_not_uploaded_but_one_with_a_recipient_is()
    {
        await using var env = await SyncedAsync();
        await env.Sync.SaveDraftAsync(new Draft(env.Id, "blank", bodyHtml: "<div><br></div>"));
        await env.Sync.SaveDraftAsync(new Draft(env.Id, "to", to: Bob, bodyHtml: "<div><br></div>"));
        await env.Sync.SyncNowAsync();
        Assert.Equal(1, env.Gmail.With(s => s.Drafts.Count));
        Assert.Null(await env.Store.GetDraftAsync(env.Id, "blank"));
    }

    [Fact]
    public async Task Discarding_deletes_the_remote_draft()
    {
        await using var env = await SyncedAsync();
        await env.Sync.SaveDraftAsync(DraftOf(env));
        await env.Sync.SyncNowAsync();
        await env.Sync.DiscardDraftAsync("d1");
        Assert.Empty(await env.Store.GetDraftsAsync(env.Id));
        await env.Sync.SyncNowAsync();
        Assert.Empty(env.Gmail.With(s => s.Drafts.ToList()));
        Assert.Null(await env.Store.GetDraftAsync(env.Id, "d1"));
    }

    [Fact]
    public async Task A_draft_never_uploaded_is_just_dropped()
    {
        await using var env = await SyncedAsync();
        await env.Sync.SaveDraftAsync(DraftOf(env));
        await env.Sync.DiscardDraftAsync("d1");
        await env.Sync.SyncNowAsync();
        Assert.Empty(env.Gmail.With(s => s.Drafts.ToList()));
        Assert.Null(await env.Store.GetDraftAsync(env.Id, "d1"));
    }

    [Fact]
    public async Task A_draft_made_on_another_device_comes_in()
    {
        await using var env = await SyncedAsync();
        env.Gmail.With(s => s.Drafts["remote-9"] = string.Empty);
        env.Clock.Advance(400);
        await env.Sync.SyncNowAsync();
        Assert.Contains(await env.Store.GetDraftsAsync(env.Id), draft => draft.RemoteId == "remote-9");
    }

    [Fact]
    public async Task Sending_a_draft_removes_it_everywhere()
    {
        await using var env = await SyncedAsync();
        await env.Sync.SaveDraftAsync(DraftOf(env));
        await env.Sync.SyncNowAsync();
        await env.Sync.SendAsync(SendingTests.Outgoing(), draftId: "d1", undoDelay: TimeSpan.Zero);
        await env.Sync.SyncNowAsync();
        Assert.Null(await env.Store.GetDraftAsync(env.Id, "d1"));
        Assert.Empty(env.Gmail.With(s => s.Drafts.ToList()));
    }
}
