using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>Port of Swift <c>ConversationPrintDocumentTests</c>.</summary>
public sealed class ConversationPrintDocumentTests
{
    private static ConversationContent Content()
    {
        var first = new ConversationMessage
        {
            Id = "m1",
            Sender = new ConversationParticipant("Marina <b>", "marina@example.test"),
            To = [new ConversationParticipant("Lia", "lia@example.test", IsMe: true)],
            Date = DateTimeOffset.FromUnixTimeSeconds(0),
            Html = "<p>Hi</p><img src=\"cid:logo\"><img src=\"https://tracker.example/x.gif\">",
            PlainText = "Hi",
            Attachments = [new ConversationAttachment("p1", "plan.pdf", 2_000, "application/pdf")],
            Inline = new Dictionary<string, InlineResource> { ["logo"] = new(new byte[] { 1, 2, 3 }, "image/png") },
        };
        var second = new ConversationMessage
        {
            Id = "m2",
            Sender = new ConversationParticipant(string.Empty, "x@example.test"),
            Date = DateTimeOffset.FromUnixTimeSeconds(60),
            PlainText = "a < b",
        };
        return new ConversationContent
        {
            Key = new ThreadKey(new AccountId("a"), "t"),
            Subject = "Plan <1>",
            AccountName = "Atelier",
            Messages = [first, second],
        };
    }

    [Fact]
    public void BuildsOnePageWithEveryMessageAndEscapesText()
    {
        var html = ConversationPrintDocument.Html(Content(), TimeZoneInfo.Utc);
        Assert.Contains("<h1>Plan &lt;1&gt;</h1>", html, StringComparison.Ordinal);
        Assert.Contains("Marina &lt;b&gt;", html, StringComparison.Ordinal);
        Assert.Contains("2 messages", html, StringComparison.Ordinal);
        Assert.Contains("<pre>a &lt; b</pre>", html, StringComparison.Ordinal);
        Assert.Contains("plan.pdf (2 KB)", html, StringComparison.Ordinal);
        Assert.Contains("Thu, Jan 1, 1970 at 00:00", html, StringComparison.Ordinal);
    }

    [Fact]
    public void InlineImagesBecomeDataUrlsAndTheBlockingPolicyStays()
    {
        var html = ConversationPrintDocument.Html(Content());
        Assert.Contains("src=\"data:image/png;base64,AQID\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("cid:logo", html, StringComparison.Ordinal);
        Assert.Contains("img-src data:", html, StringComparison.Ordinal);
        Assert.Contains("default-src 'none'", html, StringComparison.Ordinal);
    }
}
