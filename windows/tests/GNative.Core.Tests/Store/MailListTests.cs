using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Tests.Store;

public sealed class MailListTests
{
    [Fact]
    public async Task ThreadSummaryIsDerivedFromItsMessages()
    {
        using var fixture = new Fixture();
        var attachment = new Attachment("1", "att", "a.pdf", "application/pdf", 10);
        await fixture.Store.UpsertThreadAsync(
            fixture.AccountA.Id,
            "t1",
            [
                fixture.Message("m1", "t1", 1, labels: ["INBOX"], subject: "First", snippet: "one", from: "dan@example.test"),
                fixture.Message("m2", "t1", 3, labels: ["INBOX", "UNREAD"], subject: "Re: First", snippet: "two", attachments: [attachment]),
            ],
            historyId: 77);
        var thread = await fixture.Store.GetThreadAsync(fixture.AccountA.Id, "t1");
        Assert.NotNull(thread);
        Assert.Equal("First", thread.Subject);
        Assert.Equal("two", thread.Snippet);
        Assert.Equal(2, thread.MessageCount);
        Assert.Equal(1, thread.UnreadCount);
        Assert.True(thread.HasAttachments);
        Assert.Equal(77UL, thread.HistoryId);
        Assert.Equal(Fixture.Day(1), thread.FirstDate);
        Assert.Equal(Fixture.Day(3), thread.LastDate);
        Assert.Equal(["dan@example.test", "carol@example.test"], thread.Participants.Select(person => person.Email));
        Assert.Equal(["INBOX", "UNREAD"], thread.LabelIds);
        var messages = await fixture.Store.GetMessagesAsync(fixture.AccountA.Id, "t1");
        Assert.Equal(["m1", "m2"], messages.Select(message => message.Id));
        Assert.Equal([attachment], messages[1].Attachments);
        Assert.True(messages[1].IsUnread);
        Assert.False(messages[0].IsUnread);
    }

    [Fact]
    public async Task ReplacingAThreadDropsMessagesItNoLongerHas()
    {
        using var fixture = new Fixture();
        await fixture.Store.UpsertThreadAsync(
            fixture.AccountA.Id, "t1", [fixture.Message("m1", "t1", 1), fixture.Message("m2", "t1", 2)]);
        await fixture.Store.UpsertThreadAsync(fixture.AccountA.Id, "t1", [fixture.Message("m2", "t1", 2)]);
        Assert.Equal(["m2"], await fixture.Store.GetMessageIdsAsync(fixture.AccountA.Id, "t1"));
        await fixture.Store.DeleteMessagesAsync(fixture.AccountA.Id, ["m2"]);
        Assert.Null(await fixture.Store.GetThreadAsync(fixture.AccountA.Id, "t1"));
    }

    [Fact]
    public async Task MailboxPagesAreOrderedAndKeysetPaginated()
    {
        using var fixture = new Fixture();
        for (var index = 1; index <= 7; index++)
        {
            await fixture.PutAsync($"m{index}", index);
        }

        await fixture.PutAsync("archived", 100, labels: []);
        var inbox = StoreMailbox.ForLabel(fixture.AccountA.Id, "INBOX");
        var first = await fixture.Store.GetThreadsAsync(inbox, 3);
        Assert.Equal(["t-m7", "t-m6", "t-m5"], first.Threads.Select(thread => thread.Id));
        var second = await fixture.Store.GetThreadsAsync(inbox, 3, first.NextCursor);
        Assert.Equal(["t-m4", "t-m3", "t-m2"], second.Threads.Select(thread => thread.Id));
        var last = await fixture.Store.GetThreadsAsync(inbox, 3, second.NextCursor);
        Assert.Equal(["t-m1"], last.Threads.Select(thread => thread.Id));
        Assert.Null(last.NextCursor);
        var all = await fixture.Store.GetThreadsAsync(StoreMailbox.AllMail(fixture.AccountA.Id), 50);
        Assert.Equal("t-archived", all.Threads[0].Id);
        Assert.Equal(8, all.Threads.Count);
    }

    [Fact]
    public async Task SameDateThreadsPaginateWithoutLossOrRepeats()
    {
        using var fixture = new Fixture();
        for (var index = 1; index <= 5; index++)
        {
            await fixture.PutAsync($"s{index}", 5);
        }

        var inbox = StoreMailbox.ForLabel(fixture.AccountA.Id, "INBOX");
        var seen = new List<string>();
        MailboxCursor? cursor = null;
        do
        {
            var page = await fixture.Store.GetThreadsAsync(inbox, 2, cursor);
            seen.AddRange(page.Threads.Select(thread => thread.Id));
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        Assert.Equal(5, seen.Distinct().Count());
        Assert.Equal(5, seen.Count);
    }

    [Fact]
    public async Task UnifiedMailboxMergesAccountsNewestFirst()
    {
        using var fixture = new Fixture();
        await fixture.PutAsync("a1", 1);
        await fixture.PutAsync("b1", 2, fixture.AccountB.Id);
        await fixture.PutAsync("a2", 3);
        await fixture.PutAsync("b-sent", 9, fixture.AccountB.Id, ["SENT"]);
        var both = new[] { fixture.AccountA.Id, fixture.AccountB.Id };
        var page = await fixture.Store.GetThreadsAsync(StoreMailbox.Unified(both, "INBOX"), 10);
        Assert.Equal(["t-a2", "t-b1", "t-a1"], page.Threads.Select(thread => thread.Id));
        Assert.Equal([fixture.AccountA.Id, fixture.AccountB.Id, fixture.AccountA.Id], page.Threads.Select(thread => thread.AccountId));
        var onlyB = await fixture.Store.GetThreadsAsync(StoreMailbox.Unified([fixture.AccountB.Id], "INBOX"), 10);
        Assert.Equal(["t-b1"], onlyB.Threads.Select(thread => thread.Id));
        Assert.Empty((await fixture.Store.GetThreadsAsync(StoreMailbox.Unified([], "INBOX"))).Threads);
    }

    [Fact]
    public async Task SameThreadIdInTwoAccountsStaysSeparate()
    {
        using var fixture = new Fixture();
        foreach (var account in new[] { fixture.AccountA.Id, fixture.AccountB.Id })
        {
            await fixture.Store.UpsertThreadAsync(account, "shared", [fixture.Message("same-id", "shared", 1, account)]);
        }

        await fixture.Store.DeleteThreadAsync(fixture.AccountA.Id, "shared");
        Assert.Null(await fixture.Store.GetThreadAsync(fixture.AccountA.Id, "shared"));
        Assert.NotNull(await fixture.Store.GetThreadAsync(fixture.AccountB.Id, "shared"));
    }

    [Fact]
    public async Task UnreadCountersFollowLabelChanges()
    {
        using var fixture = new Fixture();
        await fixture.PutAsync("u1", 1, labels: ["INBOX", "UNREAD"]);
        await fixture.PutAsync("u2", 2, labels: ["INBOX", "UNREAD"]);
        await fixture.PutAsync("r1", 3, labels: ["INBOX"]);
        await fixture.PutAsync("bu", 4, fixture.AccountB.Id, ["INBOX", "UNREAD"]);
        var store = fixture.Store;
        Assert.Equal(2, (await store.GetUnreadCountsAsync(fixture.AccountA.Id))["INBOX"]);
        Assert.Equal(3, await store.GetUnreadCountAsync([fixture.AccountA.Id, fixture.AccountB.Id], "INBOX"));
        var byAccount = await store.GetUnreadCountsByAccountAsync("INBOX");
        Assert.Equal(2, byAccount.Count);
        Assert.Equal(2, byAccount[fixture.AccountA.Id]);
        Assert.Equal(1, byAccount[fixture.AccountB.Id]);
        await store.ModifyLabelsAsync(fixture.AccountA.Id, ["u1"], [], ["UNREAD"]);
        Assert.Equal(1, (await store.GetUnreadCountsAsync(fixture.AccountA.Id))["INBOX"]);
        await store.ModifyLabelsAsync(fixture.AccountA.Id, ["u2"], [], ["INBOX"]);
        Assert.False((await store.GetUnreadCountsAsync(fixture.AccountA.Id)).ContainsKey("INBOX"));
        Assert.Equal(1, (await store.GetUnreadCountsAsync(fixture.AccountB.Id))["INBOX"]);
    }

    [Fact]
    public async Task ModifyLabelsReportsOnlyEffectiveChanges()
    {
        using var fixture = new Fixture();
        await fixture.PutAsync("m1", 1, labels: ["INBOX"]);
        var changes = await fixture.Store.ModifyLabelsAsync(
            fixture.AccountA.Id, ["m1", "missing"], ["INBOX", "STARRED"], ["UNREAD"]);
        Assert.Equal([new OperationChange("m1", ["STARRED"], [])], changes);
    }

    [Fact]
    public async Task MessagesCanBeFoundByRfcMessageId()
    {
        using var fixture = new Fixture();
        var message = fixture.Message("m1", "t1", 1) with { RfcMessageId = "<abc@example.test>" };
        await fixture.Store.UpsertAsync([message]);
        Assert.Equal("m1", (await fixture.Store.GetMessageByRfcIdAsync(fixture.AccountA.Id, "<abc@example.test>"))?.Id);
        Assert.Null(await fixture.Store.GetMessageByRfcIdAsync(fixture.AccountB.Id, "<abc@example.test>"));
    }

    [Fact]
    public async Task ThreadEndsAreTheNewestMessagesSenderAndFirstRecipient()
    {
        using var fixture = new Fixture();
        await fixture.Store.UpsertThreadAsync(
            fixture.AccountA.Id,
            "t1",
            [fixture.Message("m1", "t1", 1, from: "old@example.test"), fixture.Message("m2", "t1", 2, from: "new@example.test")]);
        var ends = await fixture.Store.GetThreadEndsAsync(fixture.AccountA.Id, ["t1", "missing"]);
        Assert.Single(ends);
        Assert.Equal("new@example.test", ends["t1"].From?.Email);
        Assert.Equal("alice@example.test", ends["t1"].FirstRecipient?.Email);
    }

    [Fact]
    public async Task ModelsRoundTripWithUnicodeAndOptionalFields()
    {
        using var fixture = new Fixture();
        var message = fixture.Message("m1", "t1", 1, subject: "Reunião ☕ 日本") with
        {
            To = [new EmailAddress("x@example.test", "Doe, \"Jane\""), new EmailAddress("y@example.test")],
            References = ["<a@example.test>", "<b@example.test>"],
            DateHeader = Fixture.Day(1),
            ListId = "list.example.test",
        };
        await fixture.Store.UpsertThreadAsync(fixture.AccountA.Id, "t1", [message]);
        var loaded = (await fixture.Store.GetMessagesAsync(fixture.AccountA.Id, "t1"))[0];
        Assert.Equal(message, loaded);
    }
}

public sealed class ObservationTests
{
    [Fact]
    public async Task ListEmitsWhenItsOwnAccountChanges()
    {
        using var fixture = new Fixture();
        await using var emissions = new Emissions<IReadOnlyList<MailThread>>(
            token => fixture.Store.ObserveThreadsAsync(StoreMailbox.ForLabel(fixture.AccountA.Id, "INBOX"), cancellationToken: token));
        Assert.True(await emissions.WaitForAsync(1));
        await fixture.PutAsync("a1", 1);
        Assert.True(await emissions.WaitForAsync(2));
        var values = emissions.Values;
        Assert.Empty(values[0]);
        Assert.Equal(["t-a1"], values[^1].Select(thread => thread.Id));
    }

    [Fact]
    public async Task ChangeOnlyInAccountBDoesNotEmitForAccountAList()
    {
        using var fixture = new Fixture();
        await fixture.PutAsync("a1", 1);
        await using var emissions = new Emissions<IReadOnlyList<MailThread>>(
            token => fixture.Store.ObserveThreadsAsync(StoreMailbox.ForLabel(fixture.AccountA.Id, "INBOX"), cancellationToken: token));
        Assert.True(await emissions.WaitForAsync(1));
        await fixture.PutAsync("b1", 2, fixture.AccountB.Id);
        await fixture.PutAsync("b2", 3, fixture.AccountB.Id, ["INBOX", "UNREAD"]);
        await fixture.Store.ModifyLabelsAsync(fixture.AccountB.Id, ["b1"], ["STARRED"], []);
        // A later change of A proves the observation was alive and that B's changes produced nothing in between.
        await fixture.PutAsync("a2", 4);
        Assert.True(await emissions.WaitForAsync(2));
        await Task.Delay(200);
        var values = emissions.Values;
        Assert.Equal(2, values.Count);
        Assert.Equal(["t-a1"], values[0].Select(thread => thread.Id));
        Assert.Equal(["t-a2", "t-a1"], values[1].Select(thread => thread.Id));
    }

    [Fact]
    public async Task UnreadCountObservationIsolatesAccounts()
    {
        using var fixture = new Fixture();
        await using var emissions = new Emissions<IReadOnlyDictionary<string, int>>(
            token => fixture.Store.ObserveUnreadCountsAsync(fixture.AccountA.Id, token));
        Assert.True(await emissions.WaitForAsync(1));
        await fixture.PutAsync("b1", 1, fixture.AccountB.Id, ["INBOX", "UNREAD"]);
        await fixture.PutAsync("a1", 2, labels: ["INBOX", "UNREAD"]);
        Assert.True(await emissions.WaitForAsync(2));
        await Task.Delay(200);
        var values = emissions.Values;
        Assert.Equal(2, values.Count);
        Assert.Equal(1, values[1]["INBOX"]);
    }

    [Fact]
    public async Task UnifiedListEmitsForAnyOfItsAccounts()
    {
        using var fixture = new Fixture();
        var both = new[] { fixture.AccountA.Id, fixture.AccountB.Id };
        await using var emissions = new Emissions<IReadOnlyList<MailThread>>(
            token => fixture.Store.ObserveThreadsAsync(StoreMailbox.Unified(both, "INBOX"), cancellationToken: token));
        Assert.True(await emissions.WaitForAsync(1));
        await fixture.PutAsync("b1", 1, fixture.AccountB.Id);
        Assert.True(await emissions.WaitForAsync(2));
    }
}
