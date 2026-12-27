using GNative.Core.Imap;
using GNative.Core.Mail;
using GNative.Core.Mime;
using GNative.Core.Model;
using GNative.Core.Sync;

namespace GNative.Core.Tests.Sync;

/// <summary>The sync state machine against the in-memory Gmail (ported from SyncTests.swift of GNSync).</summary>
public sealed class SyncCycleTests
{
    private static string Hex(ulong id) => FakeGmailServer.Hex(id);

    [Fact]
    public async Task FirstSyncPaintsTheInboxAndRemembersTheCursor()
    {
        await using var env = await SyncEnv.CreateAsync();
        var ids = env.Seed(30);
        Assert.True(await env.Sync.SyncNowAsync());

        var inbox = await env.InboxAsync();
        Assert.Equal(30, inbox.Count);
        Assert.Equal(Hex(ids[0]), inbox[0].Id);
        Assert.Equal("Subject 0", inbox[0].Subject);
        Assert.IsType<AccountSyncStatus.Idle>(env.Sync.Status);

        var state = await env.Store.GetMailboxSyncStateAsync(env.Id, FakeGmailServer.AllMail);
        Assert.NotNull(state);
        Assert.NotNull(state.UidNext);
        Assert.NotNull(state.HighestModSeq);
        Assert.Equal(1u, state.UidValidity);

        // The first paint asks for the Inbox only; it does not walk All Mail.
        Assert.Equal(1, env.Gmail.CallCount("SEARCH [Gmail]/All Mail in:inbox"));
    }

    [Fact]
    public async Task TheHeaderFetchCarriesTheAttachmentIndicator()
    {
        await using var env = await SyncEnv.CreateAsync();
        var withFile = env.Gmail.Add("With a file", attachment: true);
        var plain = env.Gmail.Add("Plain");
        _ = await env.Sync.SyncNowAsync();
        var inbox = await env.InboxAsync();
        Assert.True(inbox.Single(thread => thread.Id == FakeGmailServer.Hex(withFile)).HasAttachments);
        Assert.False(inbox.Single(thread => thread.Id == FakeGmailServer.Hex(plain)).HasAttachments);
    }

    [Fact]
    public async Task TheFirstPaintIsLimitedToTheNewestMessages()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => config with { FirstPaintCount = 10 });
        _ = env.Seed(40);
        _ = await env.Sync.SyncNowAsync();
        var inbox = await env.InboxAsync();
        Assert.Equal(10, inbox.Count);
        Assert.Equal("Subject 0", inbox[0].Subject);
    }

    [Fact]
    public async Task ASecondCycleFetchesOnlyWhatChanged()
    {
        await using var env = await SyncEnv.CreateAsync();
        var ids = env.Seed(5);
        _ = await env.Sync.SyncNowAsync();
        var headersBefore = env.Gmail.CallCount("FETCH-HEADERS");

        env.Gmail.SetFlag(ids[2], "\\Seen", on: true);
        _ = await env.Sync.SyncNowAsync();

        Assert.DoesNotContain("UNREAD", await env.LabelsOfAsync(ids[2]));
        Assert.Contains("UNREAD", await env.LabelsOfAsync(ids[1]));
        Assert.Equal(1, env.Gmail.CallCount("FETCH-CHANGES [Gmail]/All Mail"));
        Assert.Equal(headersBefore, env.Gmail.CallCount("FETCH-HEADERS"));
    }

    [Fact]
    public async Task NewMailIsFetchedAnnouncedAndCarriesItsBody()
    {
        await using var env = await SyncEnv.CreateAsync();
        _ = env.Seed(3);
        _ = await env.Sync.SyncNowAsync();

        var arrived = env.Gmail.Add("Your sign-in code", body: "Your code is 482913.", from: "login@example.test");
        _ = await env.Sync.SyncNowAsync();

        var news = await env.Log.NewMessagesAsync();
        var message = Assert.Single(news);
        Assert.Equal(Hex(arrived), message.MessageId);
        Assert.Equal("Your sign-in code", message.Subject);
        Assert.Contains("482913", message.BodyText, StringComparison.Ordinal);
        Assert.Equal("login@example.test", message.SenderEmail);
        Assert.Equal(4, (await env.InboxAsync()).Count);
    }

    [Fact]
    public async Task IdleReportsNewMailWithoutWaitingForThePollInterval()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => config with { IdleEnabled = true, PollInterval = TimeSpan.FromHours(1) });
        _ = env.Seed(3);
        env.Sync.Start();
        Assert.True(await env.Log.WaitAsync(events => events.Any(EventLog.IsIdle)));
        await WaitForAsync(() => env.Gmail.IdlerCount > 0);

        var id = env.Gmail.Receive("Welcome", body: "Hello there.");
        Assert.True(await env.Log.WaitAsync(events => events.Any(e => e.Kind is SyncEventKind.NewMessages)));
        Assert.Equal(Hex(id), Assert.Single(await env.Log.NewMessagesAsync()).MessageId);
    }

    [Fact]
    public async Task AMessageMovedToTrashLeavesTheInboxAndShowsInTrash()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => config with { SweepInterval = TimeSpan.FromSeconds(1) });
        var ids = env.Seed(4);
        _ = await env.Sync.SyncNowAsync();

        // In All Mail the trashed message simply vanishes; the sweep notices, and the Trash diff finds it in the bin.
        env.Gmail.MoveToTrash(ids[1]);
        env.Clock.Advance(10);
        _ = await env.Sync.SyncNowAsync();

        Assert.Equal(3, (await env.InboxAsync()).Count);
        Assert.Contains(SystemLabel.Trash, await env.LabelsOfAsync(ids[1]));
    }

    [Fact]
    public async Task AnExpungedMessageIsDroppedBySweep()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => config with { SweepInterval = TimeSpan.FromSeconds(1) });
        var ids = env.Seed(4);
        _ = await env.Sync.SyncNowAsync();

        env.Gmail.Expunge(ids[2]);
        env.Clock.Advance(10);
        _ = await env.Sync.SyncNowAsync();

        Assert.Equal(3, (await env.InboxAsync()).Count);
        Assert.Null(await env.Store.GetMessageAsync(env.Id, Hex(ids[2])));
    }

    [Fact]
    public async Task AWrongPasswordIsTerminalAndSaysLoginExpired()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Gmail.Fault = _ => new ImapException(ImapErrorKind.AuthenticationFailed, ImapFailureCode.AuthenticationFailed, "invalid credentials");
        Assert.False(await env.Sync.SyncNowAsync());
        Assert.IsType<AccountSyncStatus.LoginExpired>(env.Sync.Status);
    }

    [Fact]
    public async Task ADroppedConnectionReadsAsOffline()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Gmail.Fault = _ => new ImapException(ImapErrorKind.Connection);
        Assert.False(await env.Sync.SyncNowAsync());
        Assert.IsType<AccountSyncStatus.Offline>(env.Sync.Status);
    }

    [Fact]
    public async Task ImapBeingDisabledIsAClearFailure()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Gmail.Fault = _ => new ImapException(ImapErrorKind.CommandFailed, ImapFailureCode.Other, "IMAP access is disabled for your domain");
        Assert.False(await env.Sync.SyncNowAsync());
        Assert.IsType<AccountSyncStatus.Failed>(env.Sync.Status);
    }

    [Fact]
    public async Task TheBackfillWalksAllMailInPipelinedWindows()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => config with { BackfillEnabled = true, FirstPaintCount = 5, BackfillBatch = 20, BackfillWindows = 2 });
        _ = env.Seed(5);
        var old = new List<ulong>();
        for (var index = 0; index < 90; index++)
        {
            old.Add(env.Gmail.Add($"Old {index}", inbox: false, ageSeconds: 100_000 + index));
        }

        _ = await env.Sync.SyncNowAsync();
        await WaitForAsync(async () => await HasAllAsync(env, old));

        // The 90 old messages are in the store though none of them is in the Inbox.
        Assert.Equal(5, (await env.InboxAsync()).Count);
        Assert.True(env.Gmail.CallCount("FETCH-HEADERS [Gmail]/All Mail") >= 3);
    }

    [Fact]
    public async Task OpeningAThreadDownloadsItsBodiesOnDemand()
    {
        await using var env = await SyncEnv.CreateAsync();
        var ids = env.Seed(3);
        _ = await env.Sync.SyncNowAsync();
        var thread = Hex(ids[0]);
        Assert.Null(await env.Store.GetBodyAsync(env.Id, thread, BodyFormat.Full));

        await env.Sync.LoadFullThreadAsync(thread);
        Assert.NotNull(await env.Store.GetBodyAsync(env.Id, thread, BodyFormat.Full));
        Assert.Equal(env.Gmail.RawOf(ids[0]), await env.Sync.RawMessageAsync(thread));
    }

    [Fact]
    public async Task LabelsCanBeCreatedRenamedAndDeleted()
    {
        await using var env = await SyncEnv.CreateAsync();
        _ = env.Seed(1);
        _ = await env.Sync.SyncNowAsync();

        Assert.Equal("Receipts", await env.Sync.CreateLabelAsync("Receipts", default));
        Assert.Contains(await env.Store.GetLabelsAsync(env.Id), label => label.Name == "Receipts" && label.Kind == LabelKind.User);
        await env.Sync.RenameLabelAsync("Receipts", "Invoices", default);
        var names = (await env.Store.GetLabelsAsync(env.Id)).Where(label => label.Kind == LabelKind.User).Select(label => label.Name).ToList();
        Assert.Equal(["Invoices"], names);
        await env.Sync.DeleteLabelAsync("Invoices", default);
        Assert.DoesNotContain(await env.Store.GetLabelsAsync(env.Id), label => label.Kind == LabelKind.User);
        var failure = await Assert.ThrowsAsync<ImapException>(() => env.Sync.DeleteLabelAsync("Invoices", default) is var task && env.Sync.CreateLabelAsync("X", default) is not null ? env.Sync.RenameLabelAsync("Nope", "Y", default) : task);
        Assert.Equal(ImapFailureCode.NonExistent, failure.Code);
    }

    private static async Task<bool> HasAllAsync(SyncEnv env, IReadOnlyList<ulong> ids)
    {
        foreach (var id in ids)
        {
            if (await env.Store.GetMessageAsync(env.Id, FakeGmailServer.Hex(id)) is null)
            {
                return false;
            }
        }

        return true;
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (!await condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.True(await condition());
    }
}

/// <summary>Actions, drafts and sending against the in-memory Gmail (ActionTests, DraftTests, SendingTests of GNSync).</summary>
public sealed class SyncActionTests
{
    [Fact]
    public async Task ArchiveRemovesTheInboxLabelOnTheServer()
    {
        await using var env = await SyncEnv.CreateAsync();
        var ids = env.Seed(3);
        _ = await env.Sync.SyncNowAsync();

        _ = await env.Sync.ArchiveAsync([FakeGmailServer.Hex(ids[1])]);
        await env.Sync.FlushOperationsAsync(force: true, CancellationToken.None);

        Assert.DoesNotContain("\\Inbox", env.Gmail.LabelsOf(ids[1]));
        Assert.Contains("\\Inbox", env.Gmail.LabelsOf(ids[0]));
        Assert.DoesNotContain(await env.InboxAsync(), thread => thread.Id == FakeGmailServer.Hex(ids[1]));
    }

    [Fact]
    public async Task ReadAndStarAreFlags()
    {
        await using var env = await SyncEnv.CreateAsync();
        var ids = env.Seed(2);
        _ = await env.Sync.SyncNowAsync();
        var thread = FakeGmailServer.Hex(ids[0]);

        _ = await env.Sync.MarkReadAsync([thread]);
        _ = await env.Sync.StarAsync([thread]);
        await env.Sync.FlushOperationsAsync(force: true, CancellationToken.None);
        Assert.Contains("\\Seen", env.Gmail.FlagsOf(ids[0]));
        Assert.Contains("\\Flagged", env.Gmail.FlagsOf(ids[0]));

        _ = await env.Sync.MarkUnreadAsync([thread]);
        _ = await env.Sync.UnstarAsync([thread]);
        await env.Sync.FlushOperationsAsync(force: true, CancellationToken.None);
        Assert.DoesNotContain("\\Seen", env.Gmail.FlagsOf(ids[0]));
        Assert.DoesNotContain("\\Flagged", env.Gmail.FlagsOf(ids[0]));
    }

    [Fact]
    public async Task TrashMovesTheMessageToTheTrashMailbox()
    {
        await using var env = await SyncEnv.CreateAsync();
        var ids = env.Seed(2);
        _ = await env.Sync.SyncNowAsync();

        _ = await env.Sync.TrashAsync([FakeGmailServer.Hex(ids[0])]);
        await env.Sync.FlushOperationsAsync(force: true, CancellationToken.None);

        Assert.True(env.Gmail.IsTrashed(ids[0]));
        Assert.Equal(1, env.Gmail.CallCount("MOVE"));
    }

    [Fact]
    public async Task ADraftIsAppendedToDraftsWithTheDraftFlag()
    {
        await using var env = await SyncEnv.CreateAsync();
        _ = await env.Sync.SyncNowAsync();
        var draft = new Draft(env.Id, subject: "Notes", to: new[] { new EmailAddress("dora@example.test") }.ToValueList(), bodyHtml: "<p>First words</p>");

        await env.Sync.SaveDraftAsync(draft);
        await env.Sync.PushDraftsAsync(CancellationToken.None);

        var ids = env.Gmail.IdsIn(FakeGmailServer.Drafts);
        var id = Assert.Single(ids);
        Assert.Contains("\\Draft", env.Gmail.FlagsOf(id));
        Assert.Equal(1, env.Gmail.CallCount("APPEND [Gmail]/Drafts"));
    }

    [Fact]
    public async Task SendingGoesThroughSmtpWithTheAccountAsEnvelopeSenderAndNeverAppendsToSent()
    {
        await using var env = await SyncEnv.CreateAsync();
        _ = await env.Sync.SyncNowAsync();
        var message = new OutgoingMessage(new Mailbox("alice@example.test"))
        {
            To = [new Mailbox("dora@example.test")],
            Cc = [new Mailbox("erin@example.test")],
            Bcc = [new Mailbox("frank@example.test")],
            Subject = "Plans",
            Html = "<p>See you.</p>",
        };

        _ = await env.Sync.SendAsync(message, undoDelay: TimeSpan.Zero);
        await env.Sync.ProcessDueSendsAsync(CancellationToken.None);

        var sent = Assert.Single(env.Submitter.Sent);
        Assert.Equal("alice@example.test", sent.Sender);
        Assert.Equal(["dora@example.test", "erin@example.test", "frank@example.test"], sent.Recipients.Order(StringComparer.Ordinal));
        var text = System.Text.Encoding.UTF8.GetString(sent.Data);
        Assert.DoesNotContain("frank@example.test", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Bcc:", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, env.Gmail.CallCount("APPEND"));
        var updates = await env.Log.SendsAsync();
        var update = updates[^1];
        Assert.IsType<SendPhase.Sent>(update.Phase);
    }

    [Fact]
    public async Task ASendRefusedForALoginIsTerminalForTheAccount()
    {
        await using var env = await SyncEnv.CreateAsync();
        _ = await env.Sync.SyncNowAsync();
        env.Submitter.Failure = new GNative.Core.Smtp.SmtpException(GNative.Core.Smtp.SmtpErrorKind.AuthenticationFailed);
        var message = new OutgoingMessage(new Mailbox("alice@example.test")) { To = [new Mailbox("dora@example.test")], Subject = "Plans", Html = "<p>x</p>" };

        _ = await env.Sync.SendAsync(message, undoDelay: TimeSpan.Zero);
        await env.Sync.ProcessDueSendsAsync(CancellationToken.None);

        Assert.Empty(env.Submitter.Sent);
        Assert.Equal(0, env.Gmail.CallCount("APPEND"));
    }
}
