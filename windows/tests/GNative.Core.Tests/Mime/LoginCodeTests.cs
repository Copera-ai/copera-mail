using GNative.Core.Mime;

namespace GNative.Core.Tests.Mime;

public class LoginCodeTests
{
    public static readonly IEnumerable<object[]> Table =
    [
        new object[] { "en: verification code is", "Your verification code", "Your verification code is 482915. It expires in 10 minutes.", Array.Empty<string>(), "code:482915" },
        new object[] { "en: code after subject", "482915 is your Acme sign-in code", "Hi,\nuse the code above to sign in.", Array.Empty<string>(), "code:482915" },
        new object[] { "en: code on its own line", "Confirm your email", "Enter this code to verify your email:\n\n  739204\n\nIf you did not ask for it, ignore this message.", Array.Empty<string>(), "code:739204" },
        new object[] { "en: one-time password", "Your one-time password", "Your OTP is 5521 and is valid for 5 minutes.", Array.Empty<string>(), "code:5521" },
        new object[] { "en: grouped digits with space", "Security code", "Your Acme security code: 123 456", Array.Empty<string>(), "code:123456" },
        new object[] { "en: grouped digits with hyphen", "Login code", "Your login code is 987-654.", Array.Empty<string>(), "code:987654" },
        new object[] { "en: alphanumeric", "Sign in to Acme", "Your sign in code is K4M9X2.", Array.Empty<string>(), "code:K4M9X2" },
        new object[] { "en: eight digits", "Verify your device", "Verification code: 12345678", Array.Empty<string>(), "code:12345678" },
        new object[] { "en: 2fa wording", "Two-factor authentication", "Your 2FA code is 304118", Array.Empty<string>(), "code:304118" },
        new object[] { "en: passcode", "Your passcode", "Passcode: 6670", Array.Empty<string>(), "code:6670" },
        new object[] { "pt: c\u00f3digo de verifica\u00e7\u00e3o", "Seu c\u00f3digo de verifica\u00e7\u00e3o", "Seu c\u00f3digo de verifica\u00e7\u00e3o \u00e9 305921. N\u00e3o compartilhe.", Array.Empty<string>(), "code:305921" },
        new object[] { "pt: c\u00f3digo de acesso", "Acesso \u00e0 sua conta", "Use o c\u00f3digo de acesso 884120 para entrar.", Array.Empty<string>(), "code:884120" },
        new object[] { "es: c\u00f3digo de verificaci\u00f3n", "Tu c\u00f3digo de verificaci\u00f3n", "Tu c\u00f3digo de verificaci\u00f3n es 771204.", Array.Empty<string>(), "code:771204" },
        new object[] { "es: inicio de sesi\u00f3n", "Inicio de sesi\u00f3n", "Introduce el c\u00f3digo 55830 para iniciar sesi\u00f3n.", Array.Empty<string>(), "code:55830" },
        new object[] { "de: anmeldecode", "Ihr Anmeldecode", "Ihr Anmeldecode lautet 640218.", Array.Empty<string>(), "code:640218" },
        new object[] { "de: best\u00e4tigungscode", "Best\u00e4tigungscode", "Ihr Best\u00e4tigungscode: 9021", Array.Empty<string>(), "code:9021" },
        new object[] { "fr: code de v\u00e9rification", "Votre code de v\u00e9rification", "Votre code de v\u00e9rification est 261904.", Array.Empty<string>(), "code:261904" },
        new object[] { "fr: connexion", "Connexion", "Utilisez le code 118273 pour finaliser votre connexion.", Array.Empty<string>(), "code:118273" },
        new object[] { "en: code before keyword on the same line", "Notice", "782301 is your verification code for Acme.", Array.Empty<string>(), "code:782301" },
        new object[] { "link: magic link in html", "Sign in to Acme", "Click the button to sign in.", new[] { "https://app.example.com/auth/magic?token=aB3dE5gH7jK9mN1pQ3sT5vX7zA9" }, "link" },
        new object[] { "link: signin path with token", "Your sign-in link", "Use this link to sign in: https://example.com/signin/verify/9f8e7d6c5b4a39281706f5e4d3c2b1a0", Array.Empty<string>(), "link" },
        new object[] { "link: login token query", "Log in to Acme", "Tap to log in", new[] { "https://acme.example.org/login?token=Zx81Lm20Qp77Rt34Vb56Nc90" }, "link" },
        new object[] { "link: verify with long id", "Verify your email", "Please verify your email to finish signing in.", new[] { "https://mail.example.net/verify/3b1f0c9a7e5d4c2b8a6f1e0d9c7b5a30" }, "link" },
        new object[] { "neg: order number", "Your order has shipped", "Order number 483920 is on its way. Verification of delivery required.", Array.Empty<string>(), "nothing" },
        new object[] { "neg: date and time", "Meeting confirmation", "Confirmation: the meeting is on 10/14/2026 at 10:30.", Array.Empty<string>(), "nothing" },
        new object[] { "neg: phone", "Verify your contact details", "Call us at (555) 123-4567 to verify.", Array.Empty<string>(), "nothing" },
        new object[] { "neg: amount", "Payment confirmation", "Your verification payment was $1234.50 charged to your card.", Array.Empty<string>(), "nothing" },
        new object[] { "neg: zip code", "Verify your address", "Verify your address: Postal code 90210, San Francisco.", Array.Empty<string>(), "nothing" },
        new object[] { "neg: brazilian cep", "Confirme seu endere\u00e7o", "Confirme o c\u00f3digo de entrega para o CEP 01310-100.", Array.Empty<string>(), "nothing" },
        new object[] { "neg: card ending", "Verification of your card", "Verification: card ending in 4242 was updated.", Array.Empty<string>(), "nothing" },
        new object[] { "neg: year", "Verification notice", "Copyright \u00a9 2026 Acme. All rights reserved. Verification code policy.", Array.Empty<string>(), "nothing" },
        new object[] { "neg: plain newsletter", "Our weekly digest", "Here are five articles we loved this week. Read more on the blog.", Array.Empty<string>(), "nothing" },
        new object[] { "neg: number without keyword", "Lunch on Friday?", "The restaurant is at 12345 Main Street, table for 6.", Array.Empty<string>(), "nothing" },
        new object[] { "neg: tracking number", "Package update", "Tracking number 9400111899 for your login hardware kit.", Array.Empty<string>(), "nothing" },
        new object[] { "neg: all letters", "Sign in", "Your sign in word is ABCDEF.", Array.Empty<string>(), "nothing" },
        new object[] { "neg: promo code", "Sale ends today", "Use promo code 2024 at checkout for a discount.", Array.Empty<string>(), "nothing" },
        new object[] { "neg: unsubscribe link", "Weekly news", "See you next week.", new[] { "https://news.example.com/unsubscribe/token/9f8e7d6c5b4a39281706f5e4d3c2b1a0" }, "nothing" },
        new object[] { "neg: link without long token", "Sign in to Acme", "Open the app to sign in.", new[] { "https://app.example.com/login" }, "nothing" },
        new object[] { "neg: link in marketing without login keyword", "Spring sale", "Shop now", new[] { "https://shop.example.com/auth/campaign/9f8e7d6c5b4a39281706f5e4d3c2b1a0" }, "nothing" },
        new object[] { "neg: code too long", "Verification", "Your verification code is 1234567890123.", Array.Empty<string>(), "nothing" },
        new object[] { "neg: code too short", "Verification", "Your verification code is 123.", Array.Empty<string>(), "nothing" },
    ];

    [Fact]
    public void TableHasAtLeastThirtyCases() => Assert.True(Table.Count() >= 30);

    [Theory]
    [MemberData(nameof(Table))]
    public void TheDetectorMatchesTheTable(string name, string subject, string text, string[] links, string want)
    {
        var uris = links.Select(l => new Uri(l)).ToList();
        var got = LoginCodeDetector.Detect(subject, text, uris);
        if (want.StartsWith("code:", StringComparison.Ordinal))
        {
            Assert.True(got?.Code == want[5..], $"{name}: expected {want}, got {got}");
        }
        else if (want == "link")
        {
            Assert.True(got?.Link is not null, $"{name}: expected a link, got {got}");
        }
        else
        {
            Assert.True(got is null, $"{name}: expected nothing, got {got}");
        }
    }

    [Fact]
    public void CiAndIdentifierMailIsNotACode()
    {
        const string Ci = "[example-org/example-repo] PR run failed: Pull Request Code Check - [Bug] [#1665] Fix login redirect (536b922)";
        const string Body = "Run failed for Pull Request Code Check\nCommit 536b922 by a contributor\nView workflow run";
        Assert.Null(LoginCodeDetector.Detect(Ci, Body));
        Assert.Null(LoginCodeDetector.Detect(Ci, Body, sender: "GitHub <notifications@github.com>"));
        Assert.Null(LoginCodeDetector.Detect("Fix verification flow (536b922)", "See commit 536b922."));
        Assert.Null(LoginCodeDetector.Detect("Sign in failed", "Login check for run 4821907 failed."));
        Assert.Null(LoginCodeDetector.Detect("Order confirmation", "Your order #12345678 is confirmed."));
        Assert.Null(LoginCodeDetector.Detect("Invoice 2026-1234", "Your invoice is attached."));
        Assert.Null(LoginCodeDetector.Detect("Sale", "Use promo code SAVE20 at checkout."));
        Assert.Null(LoginCodeDetector.Detect("Review", "Source code review 482915 is ready."));
    }

    [Fact]
    public void AGitHubVerificationCodeStillWorks()
    {
        var found = LoginCodeDetector.Detect(
            "[GitHub] Your verification code", "Your GitHub verification code is 482915.", sender: "GitHub <noreply@github.com>");
        Assert.Equal("482915", found?.Code);
        var bot = LoginCodeDetector.Detect(
            "[GitHub] Your verification code", "Your verification code is 482915.", sender: "notifications@github.com");
        Assert.Equal("482915", bot?.Code);
    }

    [Fact]
    public void ALetterCodeNeedsAnOtpLabel()
    {
        Assert.Equal("5A3F9C", LoginCodeDetector.Detect("Your verification code", "Your verification code: 5A3F9C")?.Code);
        Assert.Equal("536b922", LoginCodeDetector.Detect("Your sign-in code", "Use code: 536b922 to sign in")?.Code);
        Assert.Null(LoginCodeDetector.Detect("Login notice", "Reference 5A3F9C1 for your records. Thanks for logging in."));
    }

    [Fact]
    public void AKeywordCloseToTheCodeIsHighConfidence()
    {
        var found = LoginCodeDetector.Detect("x", "Your verification code is 482915.");
        Assert.NotNull(found);
        Assert.Equal(LoginConfidence.High, found.Confidence);
        Assert.Equal("482915", found.Code);
        Assert.Null(found.Link);
    }

    [Fact]
    public void ACodeAloneOnALineWithOnlyTheSubjectKeywordIsFound()
    {
        var text = "Hello,\n\n483920\n\n" + string.Concat(Enumerable.Repeat("x ", 150)) + "\nThanks";
        var found = LoginCodeDetector.Detect("Your login code", text);
        Assert.NotNull(found);
        Assert.Equal("483920", found.Code);
        Assert.True(found.Confidence <= LoginConfidence.High);
    }

    [Fact]
    public void TheCodeWinsOverAWeakerLink()
    {
        var links = new[] { new Uri("https://example.com/verify/9f8e7d6c5b4a39281706f5e4d3c2b1a0") };
        var found = LoginCodeDetector.Detect("Verification", "Your verification code is 482915.", links);
        Assert.Equal("482915", found?.Code);
    }

    [Fact]
    public void TheFirstBestCodeWins() =>
        Assert.Equal("111222", LoginCodeDetector.Detect("Code", "Your code is 111222. Backup code: 333444.")?.Code);

    [Fact]
    public void TheValueHasStructuralEquality()
    {
        Assert.Equal(new LoginCode(LoginCodeKind.OfCode("482915"), LoginConfidence.High), new LoginCode(LoginCodeKind.OfCode("482915"), LoginConfidence.High));
        var link = new LoginCode(LoginCodeKind.OfLink(new Uri("https://example.com/x")), LoginConfidence.Medium);
        Assert.Equal(new Uri("https://example.com/x"), link.Link);
        Assert.Null(link.Code);
    }

    [Fact]
    public void MessageContentExposesTheDetector()
    {
        var content = new MessageContent
        {
            Headers = new MessageHeaders { Subject = "Your verification code" },
            Text = "Your verification code is 482915. It expires in 10 minutes.",
        };
        Assert.Equal("482915", content.LoginCode?.Code);
        Assert.Null((content with { Text = "Nothing to see" }).LoginCode);
    }
}
