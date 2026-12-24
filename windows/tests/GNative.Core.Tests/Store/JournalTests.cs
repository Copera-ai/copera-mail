using System.Text;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Tests.Store;

public sealed class JournalTests
{
    private static async Task<IReadOnlyList<string>> LabelsAsync(Fixture fixture, string id) =>
        (await fixture.Store.GetMessageAsync(fixture.AccountA.Id, id))?.LabelIds ?? [];

    private static async Task<MailOperation> ArchiveAsync(Fixture fixture, params string[] ids)
    {
        var changes = ids.Select(id => new OperationChange(id, remove: ["INBOX"])).ToList();
        var operation = await fixture.Store.RecordAsync(fixture.AccountA.Id, OperationKind.Archive, changes);
        Assert.NotNull(operation);
        return operation;
    }

    [Fact]
    public async Task RecordingAppliesLocallyAndStoresEffectiveDeltas()
    {
        using var fixture = new Fixture();
        await fixture.PutAsync("m1", 1);
        await fixture.PutAsync("m2", 2, labels: []);
        var operation = await ArchiveAsync(fixture, "m1", "m2");
        Assert.Equal(OperationStatus.Pending, operation.Status);
        Assert.Equal([new OperationChange("m1", remove: ["INBOX"])], operation.Changes);
        Assert.Empty(await LabelsAsync(fixture, "m1"));
        Assert.Empty((await fixture.Store.GetThreadsAsync(StoreMailbox.ForLabel(fixture.AccountA.Id, "INBOX"))).Threads);
        var again = new[] { new OperationChange("m1", remove: ["INBOX"]) };
        Assert.Null(await fixture.Store.RecordAsync(fixture.AccountA.Id, OperationKind.Archive, again));
    }

    [Fact]
    public async Task UndoingAPendingEntryCancelsItAndRestoresLabels()
    {
        using var fixture = new Fixture();
        await fixture.PutAsync("m1", 1, labels: ["INBOX", "UNREAD"]);
        var operation = await ArchiveAsync(fixture, "m1");
        var undone = await fixture.Store.UndoAsync(operation.Id);
        Assert.NotNull(undone);
        Assert.Equal(OperationStatus.Cancelled, undone.Status);
        Assert.True(undone.IsUndone);
        Assert.Equal(["INBOX", "UNREAD"], await LabelsAsync(fixture, "m1"));
        Assert.Empty(await fixture.Store.GetPendingOperationsAsync());
        Assert.Equal(1, (await fixture.Store.GetUnreadCountsAsync(fixture.AccountA.Id))["INBOX"]);
    }

    [Fact]
    public async Task UndoingASentEntryQueuesTheExactInverse()
    {
        using var fixture = new Fixture();
        await fixture.PutAsync("m1", 1, labels: ["INBOX"]);
        await fixture.PutAsync("m2", 2, labels: ["INBOX", "UNREAD"]);
        var operation = await ArchiveAsync(fixture, "m1", "m2");
        await fixture.Store.MarkInFlightAsync(operation.Id);
        await fixture.Store.MarkAppliedAsync(operation.Id);
        // The user also starred m1 meanwhile: the inverse must not touch it.
        await fixture.Store.ModifyLabelsAsync(fixture.AccountA.Id, ["m1"], ["STARRED"], []);
        var inverse = await fixture.Store.UndoAsync(operation.Id);
        Assert.NotNull(inverse);
        Assert.Equal(operation.Id, inverse.InverseOf);
        Assert.Equal(OperationStatus.Pending, inverse.Status);
        Assert.Equal([["INBOX"], ["INBOX"]], inverse.Changes.Select(change => change.Add.ToArray()));
        Assert.Equal(["INBOX", "STARRED"], await LabelsAsync(fixture, "m1"));
        Assert.Equal(["INBOX", "UNREAD"], await LabelsAsync(fixture, "m2"));
        Assert.True((await fixture.Store.GetOperationAsync(operation.Id))?.IsUndone);
        await Fixture.AssertStoreErrorAsync(
            StoreErrorKind.InvalidState, $"operation {operation.Id} cannot be undone", () => fixture.Store.UndoAsync(operation.Id));
    }

    [Fact]
    public async Task LatestUndoableSkipsUndoneAndInverseEntries()
    {
        using var fixture = new Fixture();
        await fixture.PutAsync("m1", 1);
        await fixture.PutAsync("m2", 2);
        var first = await ArchiveAsync(fixture, "m1");
        var second = await ArchiveAsync(fixture, "m2");
        Assert.Equal(second.Id, (await fixture.Store.GetLatestUndoableOperationAsync(fixture.AccountA.Id))?.Id);
        await fixture.Store.UndoAsync(second.Id);
        Assert.Equal(first.Id, (await fixture.Store.GetLatestUndoableOperationAsync(fixture.AccountA.Id))?.Id);
        Assert.Null(await fixture.Store.GetLatestUndoableOperationAsync(fixture.AccountB.Id));
    }

    [Fact]
    public async Task FailuresRetryThenGiveUpAndRevert()
    {
        using var fixture = new Fixture();
        await fixture.PutAsync("m1", 1);
        var operation = await ArchiveAsync(fixture, "m1");
        await fixture.Store.MarkInFlightAsync(operation.Id);
        await fixture.Store.MarkOperationFailedAsync(operation.Id, "503", giveUp: false);
        var current = await fixture.Store.GetOperationAsync(operation.Id);
        Assert.NotNull(current);
        Assert.Equal(OperationStatus.Pending, current.Status);
        Assert.Equal(1, current.Attempts);
        Assert.Equal("503", current.LastError);
        Assert.Empty(await LabelsAsync(fixture, "m1"));
        await fixture.Store.MarkOperationFailedAsync(operation.Id, "404", giveUp: true);
        current = await fixture.Store.GetOperationAsync(operation.Id);
        Assert.Equal(OperationStatus.Reverted, current?.Status);
        Assert.Equal(["INBOX"], await LabelsAsync(fixture, "m1"));
    }

    [Fact]
    public async Task CrashRecoveryRequeuesInFlightAndPruneKeepsOpenEntries()
    {
        using var fixture = new Fixture();
        await fixture.PutAsync("m1", 1);
        await fixture.PutAsync("m2", 2);
        var first = await ArchiveAsync(fixture, "m1");
        var second = await ArchiveAsync(fixture, "m2");
        await fixture.Store.MarkInFlightAsync(first.Id);
        await fixture.Store.RecoverInFlightOperationsAsync();
        Assert.Equal([first.Id, second.Id], (await fixture.Store.GetPendingOperationsAsync()).Select(operation => operation.Id));
        await fixture.Store.MarkAppliedAsync(first.Id);
        Assert.Equal(1, await fixture.Store.PruneJournalAsync(DateTimeOffset.UtcNow.AddSeconds(60)));
        Assert.Null(await fixture.Store.GetOperationAsync(first.Id));
        Assert.NotNull(await fixture.Store.GetOperationAsync(second.Id));
    }

    [Fact]
    public async Task JournalIsIsolatedPerAccount()
    {
        using var fixture = new Fixture();
        await fixture.PutAsync("a1", 1);
        await fixture.PutAsync("b1", 1, fixture.AccountB.Id);
        await ArchiveAsync(fixture, "a1");
        await fixture.Store.RecordAsync(fixture.AccountB.Id, OperationKind.MarkRead, [new OperationChange("a1", ["STARRED"])]);
        // B's journal cannot reach A's message ids.
        Assert.Empty(await LabelsAsync(fixture, "a1"));
        Assert.Empty(await fixture.Store.GetPendingOperationsAsync(fixture.AccountB.Id));
        Assert.Single(await fixture.Store.GetPendingOperationsAsync(fixture.AccountA.Id));
    }
}

public sealed class OutboxTests
{
    private static OutboxSend NewSend(Fixture fixture, double sendAt, string draft = "d1") =>
        new(
            fixture.AccountA.Id,
            draft,
            $"<{draft}@example.test>",
            $"tok-{draft}",
            Encoding.UTF8.GetBytes("MIME"),
            Fixture.Day(sendAt),
            createdAt: Fixture.Day(0),
            updatedAt: Fixture.Day(0));

    [Fact]
    public async Task DraftsRoundTripAndHideDiscarded()
    {
        using var fixture = new Fixture();
        var draft = new Draft(
            fixture.AccountA.Id,
            "d1",
            subject: "Hi",
            to: [new EmailAddress("dan@example.test", "Dan")],
            bodyHtml: "<p>x</p>",
            updatedAt: Fixture.Day(1));
        await fixture.Store.SaveDraftAsync(draft);
        Assert.Equal(draft, await fixture.Store.GetDraftAsync(fixture.AccountA.Id, "d1"));
        draft = draft with { IsDiscarded = true };
        await fixture.Store.SaveDraftAsync(draft);
        Assert.Empty(await fixture.Store.GetDraftsAsync(fixture.AccountA.Id));
        Assert.Null(await fixture.Store.GetDraftAsync(fixture.AccountB.Id, "d1"));
        await fixture.Store.DeleteDraftAsync(fixture.AccountA.Id, "d1");
        Assert.Null(await fixture.Store.GetDraftAsync(fixture.AccountA.Id, "d1"));
    }

    [Fact]
    public async Task SendLifecycleAndUndoWindow()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        var queued = await store.EnqueueAsync(NewSend(fixture, 10));
        Assert.Empty(await store.GetDueSendsAsync(Fixture.Day(9)));
        Assert.Equal([queued.Id], (await store.GetDueSendsAsync(Fixture.Day(10))).Select(send => send.Id));
        await store.BeginAttemptAsync(queued.Id, Fixture.Day(10));
        var current = await store.GetSendAsync(queued.Id);
        Assert.NotNull(current);
        Assert.Equal(OutboxState.Sending, current.State);
        Assert.Equal(1, current.Attempts);
        Assert.True(current.IsUncertain);
        Assert.Equal(Fixture.Day(10), current.FirstAttemptAt);
        Assert.False(await store.CancelSendAsync(queued.Id));
        await store.MarkSendFailedAsync(queued.Id, "timeout", uncertain: true);
        await store.RetrySendAsync(queued.Id, Fixture.Day(11));
        await store.BeginAttemptAsync(queued.Id, Fixture.Day(11));
        await store.MarkSentAsync(queued.Id, "gm1", "gt1");
        current = await store.GetSendAsync(queued.Id);
        Assert.NotNull(current);
        Assert.Equal(OutboxState.Sent, current.State);
        Assert.Equal(2, current.Attempts);
        Assert.False(current.IsUncertain);
        Assert.Equal(Fixture.Day(10), current.FirstAttemptAt);
        Assert.Equal("gm1", current.SentMessageId);
        Assert.Equal("MIME", Encoding.UTF8.GetString(current.Mime.Span));
    }

    [Fact]
    public async Task UndoSendCancelsOnlyPendingSends()
    {
        using var fixture = new Fixture();
        var queued = await fixture.Store.EnqueueAsync(NewSend(fixture, 10));
        Assert.True(await fixture.Store.CancelSendAsync(queued.Id));
        Assert.Empty(await fixture.Store.GetDueSendsAsync(Fixture.Day(99)));
        Assert.Single(await fixture.Store.GetSendsAsync(fixture.AccountA.Id, [OutboxState.Cancelled]));
        await Fixture.AssertStoreErrorAsync(
            StoreErrorKind.NotFound, "send 4242", () => fixture.Store.MarkSentAsync(4242, "x", "y"));
    }

    [Fact]
    public async Task ScheduledSendsBecomeDueOnceAndLinkToTheOutbox()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        await store.ScheduleAsync(new ScheduledSend(fixture.AccountA.Id, "d1", Fixture.Day(5), Fixture.Day(1)));
        await store.ScheduleAsync(new ScheduledSend(fixture.AccountB.Id, "d2", Fixture.Day(8), Fixture.Day(1)));
        Assert.Equal(["d1"], (await store.GetDueScheduledSendsAsync(Fixture.Day(6))).Select(item => item.DraftId));
        await store.LinkScheduledAsync(fixture.AccountA.Id, "d1", 3, isLate: true);
        Assert.Equal(["d2"], (await store.GetDueScheduledSendsAsync(Fixture.Day(99))).Select(item => item.DraftId));
        var linked = await store.GetScheduledSendsAsync(fixture.AccountA.Id);
        Assert.Equal(3, linked[0].SendId);
        Assert.True(linked[0].IsLate);
        await store.RemoveScheduledAsync(fixture.AccountA.Id, "d1");
        Assert.Equal(["d2"], (await store.GetScheduledSendsAsync()).Select(item => item.DraftId));
    }

    [Fact]
    public async Task RequeueRefundsTheAttemptAndRecoveryMarksInterruptedSendsUncertain()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        var queued = await store.EnqueueAsync(NewSend(fixture, 1));
        await store.BeginAttemptAsync(queued.Id, Fixture.Day(1));
        await store.RequeueSendAsync(queued.Id, Fixture.Day(2), "offline", uncertain: false, refundAttempt: true);
        var requeued = await store.GetSendAsync(queued.Id);
        Assert.Equal(OutboxState.Pending, requeued?.State);
        Assert.Equal(0, requeued?.Attempts);
        await store.BeginAttemptAsync(queued.Id, Fixture.Day(2));
        await store.RecoverInterruptedSendsAsync();
        var recovered = await store.GetSendAsync(queued.Id);
        Assert.Equal(OutboxState.Pending, recovered?.State);
        Assert.True(recovered?.IsUncertain);
    }
}
