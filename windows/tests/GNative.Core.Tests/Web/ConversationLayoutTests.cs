using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>Port of Swift <c>ConversationLayoutTests</c> (layout, the line, formatting and the reply target).</summary>
public sealed class ConversationLayoutTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    private static readonly ConversationParticipant[] People =
    [
        new("Ana Bessa", "ana@nodo.example"),
        new("Rui Lobo", "rui@nodo.example"),
        new("Lia Duarte", "lia@nodo.example", IsMe: true),
    ];

    private static List<ConversationMessage> Messages(int count) =>
        Enumerable.Range(0, count).Select(index => new ConversationMessage
        {
            Id = $"m{index}",
            Sender = People[index % People.Length],
            Date = DateTimeOffset.FromUnixTimeSeconds(1_796_000_000 + (index * 86_400L)),
            PlainText = $"Message {index}",
        }).ToList();

    private static HashSet<string> Open(params string[] ids) => [.. ids];

    private static ConversationEntry.Message Card(string id) => new ConversationEntry.Message(id, MessageDisplay.Card);

    private static ConversationEntry.Message Row(string id) => new ConversationEntry.Message(id, MessageDisplay.Collapsed);

    [Fact]
    public void ShortConversationShowsEverythingAndOpensTheLast()
    {
        var list = Messages(3);
        var entries = ConversationLayout.Entries(list, ConversationLayout.InitiallyOpen(list), false, Utc);
        Assert.Equal([Row("m0"), Row("m1"), Card("m2")], entries);
    }

    [Fact]
    public void ATrailingReplyDraftDoesNotTakeTheOpenCard()
    {
        var list = Messages(3);
        list[2] = list[2] with { IsDraft = true };
        Assert.Equal(["m1"], ConversationLayout.InitiallyOpen(list));

        // A conversation of drafts only still opens its last one.
        var drafts = Messages(2).Select(message => message with { IsDraft = true }).ToList();
        Assert.Equal(["m1"], ConversationLayout.InitiallyOpen(drafts));
    }

    [Fact]
    public void FiveMessagesIsStillShort()
    {
        var entries = ConversationLayout.Entries(Messages(5), Open("m4"), false, Utc);
        Assert.Equal(5, entries.Count);
    }

    [Fact]
    public void SixMessagesFoldTheMiddle()
    {
        var entries = ConversationLayout.Entries(Messages(6), Open("m5"), false, Utc);
        Assert.Equal(5, entries.Count);
        Assert.Equal(Row("m0"), entries[0]);
        var earlier = Assert.IsType<ConversationEntry.Earlier>(entries[1]);
        Assert.Equal(["m1", "m2"], earlier.HiddenIds);
        Assert.Equal("Rui and you", earlier.Participants);
        Assert.Contains(" to ", earlier.Range, StringComparison.Ordinal);
        Assert.Equal(Row("m3"), entries[2]);
        Assert.Equal(Row("m4"), entries[3]);
        Assert.Equal(Card("m5"), entries[4]);
    }

    [Fact]
    public void TwentyFourMessagesHide20()
    {
        var entries = ConversationLayout.Entries(Messages(24), Open("m23"), false, Utc);
        var earlier = Assert.IsType<ConversationEntry.Earlier>(entries[1]);
        Assert.Equal(20, earlier.HiddenIds.Count);
        Assert.Equal(5, entries.Count);
        Assert.Equal("earlier-m1-20", earlier.Id);
    }

    [Fact]
    public void UnfoldingShowsAllInPlaceAndKeepsOpenCards()
    {
        var entries = ConversationLayout.Entries(Messages(8), Open("m2", "m7"), true, Utc);
        Assert.Equal(8, entries.Count);
        Assert.Equal(Card("m2"), entries[2]);
        Assert.Equal(Card("m7"), entries[7]);
        Assert.Equal(Row("m3"), entries[3]);
    }

    [Fact]
    public void AHiddenMessageOpenedByTheUserStaysFolded()
    {
        // Opening happens after "Show earlier" unfolds the list, so the folded view never needs to draw it.
        var entries = ConversationLayout.Entries(Messages(8), Open("m3", "m7"), false, Utc);
        Assert.Equal(5, entries.Count);
    }

    // MARK: Line

    [Fact]
    public void LineIsSolidBetweenMessagesAndDashedToAnEmptyReply() =>
        Assert.Equal([LineStyle.Solid, LineStyle.Solid, LineStyle.Dashed], ConversationLayout.Line(3, ReplyState.Idle, false));

    [Fact]
    public void LineIsSolidWhenAReplyIsUnderWay()
    {
        foreach (var state in new[] { ReplyState.InProgress, ReplyState.Sending, ReplyState.Failed, ReplyState.QueuedOffline })
        {
            Assert.Equal([LineStyle.Solid, LineStyle.Solid], ConversationLayout.Line(2, state, false));
        }
    }

    [Fact]
    public void ANewDraftIsDashedAllTheWay()
    {
        Assert.Equal([LineStyle.Dashed], ConversationLayout.Line(1, ReplyState.InProgress, true));
        var drafts = new List<ConversationMessage> { new() { Id = "d", Sender = People[2], Date = DateTimeOffset.UtcNow, IsDraft = true } };
        Assert.True(ConversationLayout.IsNewDraft(drafts));
        Assert.False(ConversationLayout.IsNewDraft(Messages(2)));
        Assert.False(ConversationLayout.IsNewDraft([]));
    }

    [Fact]
    public void NoRowsNoLine() => Assert.Empty(ConversationLayout.Line(0, ReplyState.Idle, false));

    // MARK: Formatting

    [Fact]
    public void DatesFollowTheMockFormats()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_797_588_000); // Fri Dec 18 2026 10:00 UTC
        Assert.Equal("Today 09:10", ConversationFormatting.MessageDate(now.AddSeconds(-3_000), now, Utc));
        Assert.Equal("Yesterday 10:00", ConversationFormatting.MessageDate(now.AddSeconds(-86_400), now, Utc));
        Assert.Equal("Wed 10:00", ConversationFormatting.MessageDate(now.AddSeconds(-2 * 86_400), now, Utc));
        Assert.Equal("Dec 2 10:00", ConversationFormatting.MessageDate(now.AddSeconds(-16 * 86_400), now, Utc));
    }

    [Fact]
    public void CountAndRecipientsTexts()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_797_588_000);
        var list = new List<ConversationMessage>
        {
            new() { Id = "1", Sender = People[0], Date = now.AddSeconds(-86_400) },
            new() { Id = "2", Sender = People[1], Date = now },
        };
        Assert.Equal("2 messages since Thursday", ConversationFormatting.MessageCountText(list, now, Utc));
        Assert.Equal(string.Empty, ConversationFormatting.MessageCountText([list[0]], now, Utc));
        Assert.Equal("to me", ConversationFormatting.RecipientSummary([People[2]], []));
        Assert.Equal("to me, Rui", ConversationFormatting.RecipientSummary([People[1], People[2]], []));
        Assert.Equal("212 KB", ConversationFormatting.Size(212_000));
        Assert.Equal("3.1 MB", ConversationFormatting.Size(3_100_000));
    }

    [Fact]
    public void SizesRoundLikeTheMacApp()
    {
        Assert.Equal("999 B", ConversationFormatting.Size(999));
        Assert.Equal("1 KB", ConversationFormatting.Size(1_000));
        Assert.Equal("2 KB", ConversationFormatting.Size(1_500));
        Assert.Equal("1.0 MB", ConversationFormatting.Size(1_000_000));

        // Exact binary ties go to even in C's printf (Swift's String(format:)).
        Assert.Equal("2.2 MB", ConversationFormatting.Size(2_250_000));
        Assert.Equal("2.8 MB", ConversationFormatting.Size(2_750_000));
        Assert.Equal("2 files, 4.0 MB", ConversationFormatting.AttachmentSummary(
        [
            new ConversationAttachment("a", "a.bin", 1_500_000, "application/octet-stream"),
            new ConversationAttachment("b", "b.bin", 2_500_000, "application/octet-stream"),
        ]));
    }

    [Fact]
    public void ReplyTargetSkipsMyOwnMessages()
    {
        var content = new ConversationContent
        {
            Key = new ThreadKey(new AccountId("a"), "t"),
            Subject = "s",
            AccountName = "Nodo",
            Messages =
            [
                new ConversationMessage { Id = "1", Sender = People[0], To = [People[2]], Date = DateTimeOffset.UtcNow },
                new ConversationMessage { Id = "2", Sender = People[2], To = [People[0], People[1]], Date = DateTimeOffset.UtcNow },
            ],
        };
        Assert.Equal("Ana", content.ReplyTarget?.FirstName);
        Assert.Equal(["Ana Bessa", "Rui Lobo"], content.ReplyAllNames);
    }
}
