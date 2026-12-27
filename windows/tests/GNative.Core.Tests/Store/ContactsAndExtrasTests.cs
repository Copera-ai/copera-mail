using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Tests.Store;

public sealed class ContactsTests
{
    [Fact]
    public async Task SentFrequencyAndRecencyRankFirst()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        var id = fixture.AccountA.Id;
        await store.HarvestContactsAsync(
            id, [new EmailAddress("maria@example.test", "Maria Souza"), new EmailAddress("marta@example.test", "Marta Dir")], Fixture.Day(1));
        var marco = new EmailAddress("Marco@Example.test", "Marco Polo");
        for (var index = 0; index < 3; index++)
        {
            await store.RecordSentRecipientsAsync(id, [marco], Fixture.Day(10));
        }

        await store.RecordSentRecipientsAsync(id, [new EmailAddress("maria@example.test")], Fixture.Day(20));
        var ranked = await store.GetSuggestionsAsync(id, "mar");
        Assert.Equal(["marco@example.test", "maria@example.test", "marta@example.test"], ranked.Select(item => item.Email));
        Assert.True(ranked.Zip(ranked.Skip(1)).All(pair => pair.First.Score > pair.Second.Score));
        Assert.Equal(["marco@example.test"], (await store.GetSuggestionsAsync(id, "marco poL")).Select(item => item.Email));
        Assert.Equal(2, (await store.GetSuggestionsAsync(id, "ma", 2)).Count);
        Assert.Empty(await store.GetSuggestionsAsync(id, "zzz"));
        // A prefix of the domain suggests too.
        Assert.Equal(2, (await store.GetSuggestionsAsync(id, "example.te", 2)).Count);
        Assert.Equal(["marco@example.test"], (await store.GetSuggestionsAsync(id, "marco@exa")).Select(item => item.Email));
    }

    [Fact]
    public async Task BlocklistAndAccountScope()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        await store.HarvestContactsAsync(fixture.AccountA.Id, [new EmailAddress("bot@example.test", "Spam Bot")], Fixture.Day(1));
        Assert.Single(await store.GetSuggestionsAsync(fixture.AccountA.Id, "bot"));
        Assert.Empty(await store.GetSuggestionsAsync(fixture.AccountB.Id, "bot"));
        await store.BlockAsync("BOT@example.test", fixture.AccountA.Id);
        Assert.Empty(await store.GetSuggestionsAsync(fixture.AccountA.Id, "bot"));
        await store.UnblockAsync("bot@example.test", fixture.AccountA.Id);
        Assert.Single(await store.GetSuggestionsAsync(fixture.AccountA.Id, "bot"));
    }

    [Fact]
    public async Task HeaderUpsertsHarvestTheAddressesTheyCarry()
    {
        using var fixture = new Fixture();
        var id = fixture.AccountA.Id;
        await fixture.Store.UpsertHeadersAsync(
            id,
            [
                new MessageHeaderRecord
                {
                    MessageId = "a1",
                    ThreadId = "t1",
                    AllMailUid = 1,
                    InternalDate = Fixture.Day(3),
                    From = new EmailAddress("dora@example.test", "Dora Test"),
                    To = new[] { new EmailAddress("alice@example.test") }.ToValueList(),
                    LabelIds = new[] { SystemLabel.Inbox }.ToValueList(),
                },
            ]);
        Assert.Equal(["dora@example.test"], (await fixture.Store.GetSuggestionsAsync(id, "dora")).Select(item => item.Email));
    }
}

public sealed class ExtrasTests
{
    [Fact]
    public async Task SignaturesAndAssignments()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        await store.SaveSignatureAsync(new Signature("Work", "s1", "<b>A</b>", 1));
        await store.SaveSignatureAsync(new Signature("Home", "s2", position: 0));
        Assert.Equal(["s2", "s1"], (await store.GetSignaturesAsync()).Select(item => item.Id));
        await store.AssignAsync(new SignatureAssignment(fixture.AccountA.Id, "alice@example.test", "s1", "s2"));
        Assert.Equal("s1", (await store.GetSignatureAssignmentAsync(fixture.AccountA.Id, "ALICE@example.test"))?.NewMessageSignatureId);
        await store.DeleteSignatureAsync("s1");
        var after = await store.GetSignatureAssignmentAsync(fixture.AccountA.Id, "alice@example.test");
        Assert.Null(after?.NewMessageSignatureId);
        Assert.Equal("s2", after?.ReplySignatureId);
    }

    [Fact]
    public async Task TemplatesRoundTrip()
    {
        using var fixture = new Fixture();
        var template = new Template(
            "Intro",
            "t1",
            "Hello",
            "<p>hi</p>",
            to: [new EmailAddress("x@example.test")],
            cc: [new EmailAddress("y@example.test", "Y")],
            position: 2);
        await fixture.Store.SaveTemplateAsync(template);
        Assert.Equal([template], await fixture.Store.GetTemplatesAsync());
        await fixture.Store.DeleteTemplateAsync("t1");
        Assert.Empty(await fixture.Store.GetTemplatesAsync());
    }

    [Fact]
    public async Task SnoozesWakeInOrder()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        var late = new Snooze(fixture.AccountA.Id, "t1", Fixture.Day(9), Fixture.Day(1), operationId: 4, remoteLabelId: "L9");
        await store.SaveSnoozeAsync(late);
        await store.SaveSnoozeAsync(new Snooze(fixture.AccountB.Id, "t2", Fixture.Day(5), Fixture.Day(1)));
        Assert.Equal(["t2"], (await store.GetDueSnoozesAsync(Fixture.Day(6))).Select(item => item.ThreadId));
        Assert.Equal(["t2", "t1"], (await store.GetDueSnoozesAsync(Fixture.Day(10))).Select(item => item.ThreadId));
        Assert.Equal(late, await store.GetSnoozeAsync(fixture.AccountA.Id, "t1"));
        await store.RemoveSnoozeAsync(fixture.AccountA.Id, "t1");
        Assert.Empty(await store.GetSnoozesAsync(fixture.AccountA.Id));
    }

    [Fact]
    public async Task PinsArePerAccountAndNewestFirst()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        await store.PinAsync(fixture.AccountA.Id, "t1", Fixture.Day(1));
        await store.PinAsync(fixture.AccountA.Id, "t2", Fixture.Day(2));
        await store.PinAsync(fixture.AccountB.Id, "t1", Fixture.Day(3));
        Assert.Equal(["t2", "t1"], (await store.GetPinsAsync(fixture.AccountA.Id)).Select(item => item.ThreadId));
        await store.UnpinAsync(fixture.AccountA.Id, "t1");
        Assert.False(await store.IsPinnedAsync(fixture.AccountA.Id, "t1"));
        Assert.True(await store.IsPinnedAsync(fixture.AccountB.Id, "t1"));
    }

    [Fact]
    public async Task RemovingAnAccountDeletesItsDataAndOnlyItsData()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        foreach (var owner in new[] { fixture.AccountA.Id, fixture.AccountB.Id })
        {
            await fixture.PutAsync($"m-{owner.Value}", 1, owner, ["INBOX", "UNREAD"]);
            await store.ReplaceLabelsAsync(owner, [new Label("INBOX", owner, "INBOX", LabelKind.System)]);
            await store.SetMailboxSyncStateAsync(new MailboxSyncState(owner, "INBOX", 1, 5, 9));
            await store.SaveDraftAsync(new Draft(owner));
            await store.PinAsync(owner, "t", Fixture.Day(1));
            await store.SaveSnoozeAsync(new Snooze(owner, "t", Fixture.Day(2)));
            await store.RecordSentRecipientsAsync(owner, [new EmailAddress("z@example.test")]);
            await store.EnqueueAsync(new OutboxSend(owner, "d", "<d>", "t", Array.Empty<byte>(), Fixture.Day(1)));
            await store.RecordAsync(owner, OperationKind.Archive, [new OperationChange($"m-{owner.Value}", remove: ["INBOX"])]);
        }

        await store.RemoveAccountAsync(fixture.AccountA.Id);
        var tables = new[]
        {
            "threads", "messages", "message_labels", "thread_labels", "labels", "mailbox_sync_state",
            "drafts", "pins", "snoozes", "contacts", "sends", "operations",
        };
        var counts = await store.ReadAsync(
            db => tables.Select(table => db.Scalar<long>($"SELECT COUNT(*) FROM {table} WHERE account_id = ?", fixture.AccountA.Id.Value)).ToList());
        Assert.All(counts, count => Assert.Equal(0, count));
        Assert.Equal([fixture.AccountB.Id], (await store.GetAccountsAsync()).Select(account => account.Id));
        Assert.NotNull(await store.GetThreadAsync(fixture.AccountB.Id, "t-m-account-b"));
        Assert.False((await store.GetUnreadCountsAsync(fixture.AccountB.Id)).ContainsKey("INBOX"));
        Assert.Equal(9UL, (await store.GetMailboxSyncStateAsync(fixture.AccountB.Id, "INBOX"))?.HighestModSeq);
    }
}
