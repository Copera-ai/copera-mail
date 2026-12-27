using GNative.Core.Mime;
using static GNative.Core.Tests.Mime.Fixtures;

namespace GNative.Core.Tests.Mime;

public class CalendarInviteTests
{
    [Fact]
    public void ReadsTheInviteOfTheFixture()
    {
        var message = Parse("calendar_invite.eml");
        var invite = message.Calendars[0].Invite;
        Assert.NotNull(invite);
        Assert.Equal("Planning meeting", invite.Title);
        Assert.Equal("REQUEST", invite.Method);
        Assert.Equal("Ana Beltr\u00e3o", invite.Organizer?.Name);
        Assert.True(invite.Organizer?.Address.EndsWith("example.org", StringComparison.Ordinal));
        Assert.NotNull(invite.Start);
        Assert.NotNull(invite.End);
        Assert.True(invite.End > invite.Start);
    }

    [Fact]
    public void ParsesUtcZonedAndAllDayDates()
    {
        var text = "BEGIN:VCALENDAR\r\nMETHOD:REQUEST\r\nBEGIN:VEVENT\r\nUID:u1@example.com\r\nSUMMARY:Long\r\n  title\\, with comma\r\n"
            + "DTSTART:20231003T173000Z\r\nDTEND;TZID=America/Sao_Paulo:20231003T150000\r\nLOCATION:Room 1\r\n"
            + "ORGANIZER;CN=\"Ana B\":mailto:ana@example.org\r\nATTENDEE;CN=Bob:mailto:bob@example.net\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
        var invite = CalendarInvite.Parse(text);
        Assert.NotNull(invite);
        Assert.Equal("u1@example.com", invite.Uid);
        Assert.Equal("Long title, with comma", invite.Title);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_696_354_200), invite.Start);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_696_356_000), invite.End);
        Assert.False(invite.IsAllDay);
        Assert.Equal("Room 1", invite.Location);
        Assert.Equal(new Mailbox("Ana B", "ana@example.org"), invite.Organizer);
        Assert.Equal([new Mailbox("Bob", "bob@example.net")], invite.Attendees);

        var allDay = CalendarInvite.Parse("BEGIN:VEVENT\nDTSTART;VALUE=DATE:20231003\nSUMMARY:Holiday\nEND:VEVENT");
        Assert.NotNull(allDay);
        Assert.True(allDay.IsAllDay);
        Assert.Equal("Holiday", allDay.Title);
    }

    [Fact]
    public void TextWithoutAnEventIsNotAnInvite()
    {
        Assert.Null(CalendarInvite.Parse("BEGIN:VCALENDAR\nEND:VCALENDAR"));
        Assert.Null(CalendarInvite.Parse(string.Empty));
    }
}

public class HeaderEditorTests
{
    private static readonly byte[] Mime = Bytes("From: a@example.com\r\nX-Copera-Mail-Send-At: 1\r\n 2\r\nSubject: hi\r\n\r\nX-Copera-Mail-Send-At: body\r\n");

    [Fact]
    public void ReadsTheUnfoldedValueOfTheFirstHeaderOnly()
    {
        Assert.Equal("1 2", MessageHeaderEditor.Value(Mime, "x-copera-mail-send-at"));
        Assert.Equal("hi", MessageHeaderEditor.Value(Mime, "Subject"));
        Assert.Null(MessageHeaderEditor.Value(Mime, "Missing"));
    }

    [Fact]
    public void AddingPrependsWhenAbsentAndKeepsWhenPresent()
    {
        var added = MessageHeaderEditor.Adding(Mime, MessageHeaderEditor.SendIdHeader, "abc");
        Assert.StartsWith("X-Copera-Mail-Send-Id: abc\r\nFrom:", Lossy(added), StringComparison.Ordinal);
        Assert.Equal(Mime, MessageHeaderEditor.Adding(Mime, "Subject", "other"));
    }

    [Fact]
    public void RemovingTakesTheContinuationLinesAndOnlyTheHeaderBlock()
    {
        var removed = MessageHeaderEditor.Removing(Mime, MessageHeaderEditor.SendAtHeader);
        Assert.Equal("From: a@example.com\r\nSubject: hi\r\n\r\nX-Copera-Mail-Send-At: body\r\n", Lossy(removed));
        Assert.Equal(Mime, MessageHeaderEditor.Removing(Mime, "Missing"));
    }

    [Fact]
    public void SettingReplaces()
    {
        var updated = MessageHeaderEditor.Setting(Mime, MessageHeaderEditor.SendAtHeader, "99");
        Assert.Equal("99", MessageHeaderEditor.Value(updated, MessageHeaderEditor.SendAtHeader));
        Assert.Equal(3, Lossy(updated).Split("X-Copera-Mail-Send-At").Length);
    }

    [Fact]
    public void WorksWithLfOnlyMessages()
    {
        var lf = Bytes("From: a@example.com\nX-Copera-Mail-Send-Id: z\nSubject: hi\n\nbody");
        Assert.Equal("z", MessageHeaderEditor.Value(lf, "X-Copera-Mail-Send-Id"));
        Assert.Equal("From: a@example.com\nSubject: hi\n\nbody", Lossy(MessageHeaderEditor.Removing(lf, "X-Copera-Mail-Send-Id")));
    }

    [Fact]
    public void BuiltMessagesCarryTheSendHeadersAfterEditing()
    {
        var message = new OutgoingMessage(new Mailbox("a@example.com"))
        {
            To = [new Mailbox("b@example.com")],
            MessageId = "x@example.com",
            Date = 1,
        };
        var built = MessageBuilder.Build(message);
        var queued = MessageHeaderEditor.Setting(
            MessageHeaderEditor.Setting(built.Raw, MessageHeaderEditor.SendIdHeader, "id-1"),
            MessageHeaderEditor.SendAtHeader, "1700000000000");
        Assert.Equal("id-1", MessageHeaderEditor.Value(queued, MessageHeaderEditor.SendIdHeader));
        Assert.Equal("x@example.com", MessageReader.ParseRaw(queued).Headers.MessageId);
    }
}

public class SnippetTests
{
    [Fact]
    public void GmailSnippetEntitiesAreDecoded()
    {
        Assert.Equal("We're sure who's in", HtmlText.DecodeSnippet("We&#39;re sure who&#39;s in"));
        Assert.Equal("Q&A \"hi\" <b> \U0001F600 \u00E9", HtmlText.DecodeSnippet("Q&amp;A &quot;hi&quot; &lt;b&gt; &#x1F600; &#233;"));
        Assert.Equal("plain text, 5 &lt 6 & more", HtmlText.DecodeSnippet("plain text, 5 &lt 6 & more"));
    }
}

public class DraftTextTests
{
    private const string Quote = "<div class=\"gmail_quote\"><div class=\"gmail_attr\">On Mon, Bob wrote:<br></div>"
        + "<blockquote class=\"gmail_quote\">Original text</blockquote></div>";

    [Fact]
    public void ADraftWithOnlyTheQuoteHasNoText()
    {
        var result = QuoteDetector.DraftText("<div><br></div>" + Quote);
        Assert.True(result.Text.Length == 0 && result.HasQuote);
    }

    [Fact]
    public void TheUsersTextComesWithoutTheQuote()
    {
        var result = QuoteDetector.DraftText("<div>Sounds good</div><br>" + Quote);
        Assert.True(result.Text == "Sounds good" && result.HasQuote);
    }

    [Fact]
    public void WithoutAQuoteItIsTheWholeVisibleText()
    {
        var result = QuoteDetector.DraftText("<p>Hello &amp; welcome</p>");
        Assert.True(result.Text == "Hello & welcome" && !result.HasQuote);
        Assert.Equal(0, QuoteDetector.DraftText("<div><br></div>").Text.Length);
    }
}
