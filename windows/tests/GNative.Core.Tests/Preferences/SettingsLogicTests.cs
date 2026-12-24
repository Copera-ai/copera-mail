using GNative.Core.Preferences;

namespace GNative.Core.Tests.Preferences;

// Ported from Tests/GNCoreTests/Preferences/SettingsLogicTests.swift (the preference-store test is in PreferencesStoreTests).
public class SettingsLogicTests
{
    private static FilterDraft Sentry => new()
    {
        From = "sentry.io",
        HasWords = "TokenExpiredError",
        SkipInbox = true,
        ApplyLabel = true,
        LabelId = "Label_1",
        LabelName = "Incidents",
    };

    [Fact]
    public void HexIsNormalizedOrRejected()
    {
        Assert.Equal("#3FA7D6", HexColor.Normalize("#3fa7d6"));
        Assert.Equal("#3FA7D6", HexColor.Normalize("3FA7D6"));
        Assert.Equal("#33FFAA", HexColor.Normalize(" #3fa "));
        foreach (var bad in new[] { "", "#", "#12", "#12345", "#1234567", "zzzzzz", "#12 456", "#ÅÅÅÅÅÅ" })
        {
            Assert.Null(HexColor.Normalize(bad));
        }

        Assert.True(HexColor.IsValid("#000000") && !HexColor.IsValid("#00000g"));
    }

    [Fact]
    public void HueRoundTripsThroughTheStrip()
    {
        Assert.Equal(HexColor.FromHue(0), HexColor.FromHue(360));
        for (var degrees = 0.0; degrees < 360; degrees += 20)
        {
            var hex = HexColor.FromHue(degrees);
            Assert.True(HexColor.IsValid(hex));
            var back = HexColor.Hue(hex) ?? throw new InvalidOperationException("no hue");
            var gap = Math.Min(Math.Abs(back - degrees), 360 - Math.Abs(back - degrees));
            Assert.True(gap < 1.5, $"{degrees} -> {hex} -> {back}");
        }

        Assert.Equal(0, HexColor.Hue("#808080"));
        Assert.Null(HexColor.Hue("nope"));
    }

    [Fact]
    public void ByteTextAndShares()
    {
        Assert.Equal("900 MB", ByteText.Text(900_000_000));
        Assert.Equal("1.8 GB", ByteText.Text(1_800_000_000));
        Assert.Equal("2 KB", ByteText.Text(2_000));
        Assert.Equal("12 B", ByteText.Text(12));
        Assert.Equal("0 B", ByteText.Text(-5));
        var shares = ByteText.Shares([900, 700, 200]);
        Assert.True(shares.Sum() > 0.999 && shares[0] == 0.5);
        Assert.Equal([0.0, 0.0], ByteText.Shares([0, 0]));
    }

    [Fact]
    public void SummarySentenceFollowsTheFields()
    {
        Assert.Equal("Mail from sentry.io with “TokenExpiredError” skips the Inbox and gets Incidents.", Sentry.Summary);
        Assert.Equal("from:sentry.io TokenExpiredError", Sentry.QueryLine);
        Assert.Equal("Skip the Inbox, apply Incidents", Sentry.ActionsLine);

        var invoice = new FilterDraft { Subject = "invoice", MarkRead = true, ApplyLabel = true, LabelName = "Invoices", LabelId = "Label_2" };
        Assert.Equal("subject:invoice", invoice.QueryLine);
        Assert.Equal("Mark as read, apply Invoices", invoice.ActionsLine);
        Assert.Equal("Mail with the subject “invoice” is marked as read and gets Invoices.", invoice.Summary);

        var everything = new FilterDraft
        {
            To = "me@example.com",
            DoesntHave = "unsubscribe",
            HasAttachment = true,
            Star = true,
            ForwardEnabled = true,
            ForwardTo = "a@example.org",
            MoveToTrash = true,
        };
        Assert.Equal(
            "Mail to me@example.com without “unsubscribe” that has an attachment gets a star, is forwarded to a@example.org and goes to the Trash.",
            everything.Summary);
        Assert.Equal("to:me@example.com -unsubscribe has:attachment", everything.QueryLine);
    }

    [Fact]
    public void SummaryWithoutCriteriaOrActions()
    {
        Assert.Equal("Every message does nothing yet.", new FilterDraft().Summary);
        var draft = new FilterDraft { From = "a@example.com" };
        Assert.Equal("Mail from a@example.com does nothing yet.", draft.Summary);
        Assert.Equal("No actions", draft.ActionsLine);
        // A label switched on without a label name adds nothing to the sentence.
        draft = draft with { ApplyLabel = true };
        Assert.Equal("Mail from a@example.com does nothing yet.", draft.Summary);
    }

    [Fact]
    public void Validation()
    {
        Assert.True(Sentry.IsValid);
        Assert.Equal("Add at least one thing to match.", new FilterDraft().Problem);
        var noAction = new FilterDraft { From = "a@example.com" };
        Assert.Equal("Choose at least one action.", noAction.Problem);
        Assert.Equal("Choose a label to apply.", (noAction with { ApplyLabel = true }).Problem);
        var forward = noAction with { ForwardEnabled = true, ForwardTo = "not an address" };
        Assert.Equal("Forward to needs an address.", forward.Problem);
        Assert.True((forward with { ForwardTo = "ok@example.org" }).IsValid);
        // Whitespace alone is not a criterion.
        Assert.Equal("Add at least one thing to match.", new FilterDraft { From = "   ", Star = true }.Problem);
    }
}
