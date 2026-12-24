using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>Port of Swift <c>LoginCodeBannerTests</c>.</summary>
public sealed class LoginCodeBannerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private static readonly ConversationParticipant Sender = new("Acme Accounts", "no-reply@accounts.acme.example");
    private static readonly ConversationParticipant Me = new("Lia", "lia@example.test", IsMe: true);

    private static ConversationMessage Message(
        string id, double minutesAgo, string? code = null, Uri? link = null, bool draft = false, ConversationParticipant? from = null) =>
        new()
        {
            Id = id,
            Sender = from ?? Sender,
            Date = Now.AddMinutes(-minutesAgo),
            IsDraft = draft,
            LoginCode = code,
            LoginLink = link,
        };

    [Fact]
    public void TheNewestMessageWithACodeWins()
    {
        var banner = LoginCodeBanner.Latest(
        [
            Message("a", 30, "111111"),
            Message("b", 12, "222222"),
            Message("c", 2, "333333"),
            Message("d", 1),
        ]);
        Assert.Equal(new LoginCodeKind.Code("333333"), banner?.Kind);
        Assert.Equal("c", banner?.MessageId);
    }

    [Fact]
    public void TheOrderOfTheMessagesDoesNotMatter()
    {
        var banner = LoginCodeBanner.Latest([Message("c", 2, "333333"), Message("a", 30, "111111")]);
        Assert.Equal(new LoginCodeKind.Code("333333"), banner?.Kind);
    }

    [Fact]
    public void DraftsAndOwnMessagesDoNotCount()
    {
        var messages = new List<ConversationMessage>
        {
            Message("a", 30, "111111"),
            Message("d", 1, "999999", draft: true),
            Message("m", 1, "888888", from: Me),
        };
        Assert.Equal("a", LoginCodeBanner.Latest(messages)?.MessageId);
        Assert.Null(LoginCodeBanner.Latest([Message("x", 1)]));
    }

    [Fact]
    public void ALinkShowsWhenTheMessageHasNoCode()
    {
        var url = new Uri("https://app.example.test/auth/magic?token=abc");
        var banner = LoginCodeBanner.Latest([Message("a", 1, link: url)]);
        Assert.Equal(new LoginCodeKind.Link(url), banner?.Kind);
    }

    [Fact]
    public void TheCaptionNamesTheLatestEmailOnlyWithSeveralCodes()
    {
        var several = LoginCodeBanner.Latest([Message("a", 30, "111111"), Message("b", 2, "222222")]);
        Assert.Equal("from the latest email", several?.Caption);
        Assert.Null(LoginCodeBanner.Latest([Message("a", 30, "111111"), Message("b", 1)])?.Caption);
    }

    [Fact]
    public void GroupsAndAccessibilityLabel()
    {
        Assert.Equal(["811", "523"], LoginCodeBanner.Groups("811523"));
        Assert.Equal(["1234", "5678"], LoginCodeBanner.Groups("12345678"));
        Assert.Equal(["5A3F9C1"], LoginCodeBanner.Groups("5A3F9C1"));
        Assert.Equal(["4821"], LoginCodeBanner.Groups("4821"));
        Assert.Equal("Login code 8 1 1 5 2 3", LoginCodeBanner.AccessibilityLabel("811523"));
    }
}
