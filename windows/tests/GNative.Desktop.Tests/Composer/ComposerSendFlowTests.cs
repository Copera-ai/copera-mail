using GNative.Core.Mail;
using GNative.Desktop.Composer;
using static GNative.Desktop.Tests.Composer.ComposerFixtures;

namespace GNative.Desktop.Tests.Composer;

internal sealed class FakeBackend : IComposerBackend
{
    public List<OutgoingDraft> Sent { get; } = [];

    public List<long> Cancelled { get; } = [];

    public List<OutgoingDraft> Saved { get; } = [];

    public bool WindowOpen { get; set; } = true;

    public bool Fail { get; set; }

    public Exception? DiscardFailure { get; set; }

    public List<Guid> Discarded { get; } = [];

    public Task<SendTicket> SendAsync(OutgoingDraft draft, TimeSpan undoDelay, CancellationToken cancellationToken = default)
    {
        if (Fail)
        {
            throw new InvalidOperationException("offline");
        }

        Sent.Add(draft);
        return Task.FromResult(new SendTicket(Sent.Count, draft.From.AccountId, draft.ScheduledAt));
    }

    public Task<bool> CancelAsync(SendTicket ticket, CancellationToken cancellationToken = default)
    {
        if (!WindowOpen)
        {
            return Task.FromResult(false);
        }

        Cancelled.Add(ticket.Id);
        return Task.FromResult(true);
    }

    public Task SaveAsync(OutgoingDraft draft, CancellationToken cancellationToken = default)
    {
        Saved.Add(draft);
        return Task.CompletedTask;
    }

    public Task DiscardAsync(Guid draftId, AccountId account, CancellationToken cancellationToken = default)
    {
        Discarded.Add(draftId);
        return DiscardFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
    }
}

/// <summary>Ported from ComposerSendFlowTests.swift.</summary>
public class ComposerSendFlowTests
{
    private static ComposerModel Filled()
    {
        var model = new ComposerModel(
            [Senders[1]],
            signatures: Signatures,
            defaultSignatures: new Dictionary<AccountId, string> { [Atelier] = "a1" },
            initialTo: [new GNative.Core.Model.EmailAddress("marta@prado.example", "Marta Lins")],
            zone: Zone,
            clock: () => Now)
        {
            Subject = "Prado logo, round 3",
            BodyIsEmpty = false,
        };
        model.AddAttachment(new ComposerAttachment("logo.pdf", 1_400_000, "application/pdf") { Id = "f1" });
        return model;
    }

    [Fact]
    public async Task UndoSendReopensTheSameDraft()
    {
        var backend = new FakeBackend();
        var flow = new ComposerSendFlow(backend, () => TimeSpan.FromSeconds(5));
        var model = Filled();
        var draft = model.MakeOutgoing("<div dir=\"ltr\">Hi Marta</div>", "Hi Marta");
        Assert.NotNull(draft);

        var queued = Assert.IsType<SendResult.Queued>(await flow.SendAsync(draft));
        Assert.Equal(5, queued.Seconds);
        Assert.Single(backend.Sent);

        var reopened = await flow.UndoAsync(queued.Ticket);
        Assert.NotNull(reopened);
        Assert.Equal([queued.Ticket.Id], backend.Cancelled);
        var again = new ComposerModel([Senders[1]]);
        again.Restore(reopened);
        Assert.Equal(["marta@prado.example"], again.To.Select(a => a.Email));
        Assert.Equal("Prado logo, round 3", again.Subject);
        Assert.Equal("<div dir=\"ltr\">Hi Marta</div>", again.BodyHtml);
        Assert.Equal(["logo.pdf"], again.Attachments.Select(a => a.Filename));
        Assert.True(again.IsRestored);
        Assert.True(again.CanSend);
    }

    [Fact]
    public async Task UndoAfterTheWindowGivesNothingBack()
    {
        var backend = new FakeBackend();
        var flow = new ComposerSendFlow(backend, () => TimeSpan.FromSeconds(5));
        var draft = Filled().MakeOutgoing("<div>x</div>", "x");
        var queued = Assert.IsType<SendResult.Queued>(await flow.SendAsync(draft!));
        backend.WindowOpen = false;
        Assert.Null(await flow.UndoAsync(queued.Ticket));
        Assert.Empty(backend.Cancelled);
    }

    [Fact]
    public async Task AScheduledSendIsReportedAsScheduledAndCanBeUndone()
    {
        var backend = new FakeBackend();
        var flow = new ComposerSendFlow(backend, () => TimeSpan.FromSeconds(5));
        var model = Filled();
        var when = model.Now.AddSeconds(7200);
        model.SetSchedule(when);
        var draft = model.MakeOutgoing("<div>x</div>", "x");
        var scheduled = Assert.IsType<SendResult.Scheduled>(await flow.SendAsync(draft!));
        Assert.Equal(when, scheduled.Date);
        var back = await flow.UndoAsync(scheduled.Ticket);
        Assert.Equal(when, back?.ScheduledAt);
    }

    [Fact]
    public async Task AFailureIsReportedAndNothingIsKept()
    {
        var backend = new FakeBackend { Fail = true };
        var flow = new ComposerSendFlow(backend, () => TimeSpan.FromSeconds(5));
        var draft = Filled().MakeOutgoing("<div>x</div>", "x");
        Assert.Equal(new SendResult.Failed("Couldn’t send the message."), await flow.SendAsync(draft!));
    }
}
