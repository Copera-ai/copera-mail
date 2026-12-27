using GNative.Desktop.Shell;

namespace GNative.Desktop.Tests.Shell;

/// <summary>Ported from MailtoTests in SystemExtrasTests.swift, plus the Windows launch forms and the hardening.</summary>
public class MailtoTests
{
    private static MailtoDraft? Parse(string text) => MailtoParser.Parse(text);

    [Fact]
    public void APlainAddress()
    {
        Assert.Equal(new MailtoDraft { To = ["lia@example.com"] }, Parse("mailto:lia@example.com"));
    }

    [Fact]
    public void RecipientsCcSubjectAndBody()
    {
        var draft = Parse("mailto:a@example.com,b@example.org?cc=c@example.net&bcc=d@example.net&subject=Hello%20there&body=Line%20one%0D%0ALine%20two");
        Assert.NotNull(draft);
        Assert.Equal(["a@example.com", "b@example.org"], draft.To);
        Assert.Equal(["c@example.net"], draft.Cc);
        Assert.Equal(["d@example.net"], draft.Bcc);
        Assert.Equal("Hello there", draft.Subject);
        Assert.Equal("Line one\nLine two", draft.Body);
    }

    [Fact]
    public void ToInTheQueryAddsToThePath()
    {
        Assert.Equal(["a@example.com", "b@example.com"], Parse("mailto:a@example.com?to=b@example.com")!.To);
        Assert.Equal(["b@example.com"], Parse("mailto:?to=b@example.com&subject=Hi")!.To);
    }

    [Fact]
    public void PercentEncodedAddressesAndPlusSigns()
    {
        Assert.Equal(["lia@example.com"], Parse("mailto:lia%40example.com")!.To);
        Assert.Equal("1+1", Parse("mailto:a@example.com?subject=1+1")!.Subject);
    }

    [Fact]
    public void ALineBreakInTheSubjectCannotAddAHeader()
    {
        var draft = Parse("mailto:a@example.com?subject=Hi%0D%0ABcc:%20x@example.com");
        Assert.Equal("Hi Bcc: x@example.com", draft!.Subject);
        Assert.Empty(draft.Bcc);
    }

    [Fact]
    public void OtherSchemesAndUnknownHeadersAreIgnored()
    {
        Assert.Null(Parse("https://example.com"));
        Assert.Equal(["a@example.com"], Parse("MAILTO:a@example.com?x-custom=1")!.To);
        Assert.Empty(Parse("mailto:")!.To);
        Assert.Null(MailtoParser.Parse(null));
    }

    [Fact]
    public void ALineBreakInARecipientDropsThatRecipient()
    {
        // Windows hardening (the Mac keeps it): a decoded line break must not become a header in the message.
        var draft = Parse("mailto:a@example.com%0D%0ABcc:x@example.com,b@example.com?cc=c@example.net%0AX-Evil:1");
        Assert.Equal(["b@example.com"], draft!.To);
        Assert.Empty(draft.Cc);
    }

    [Fact]
    public void BadPercentEncodingStaysAsItIs()
    {
        Assert.Equal("100%", Parse("mailto:a@example.com?subject=100%")!.Subject);
        Assert.Equal("%zz", Parse("mailto:a@example.com?subject=%zz")!.Subject);
        Assert.Equal("%FF", Parse("mailto:a@example.com?subject=%FF")!.Subject);
    }

    [Fact]
    public void Utf8IsDecoded()
    {
        Assert.Equal("Caf\u00e9", Parse("mailto:a@example.com?subject=Caf%C3%A9")!.Subject);
        Assert.Equal("Caf\u00e9 \u2713", Parse("mailto:a@example.com?subject=Caf\u00e9%20%E2%9C%93")!.Subject);
    }

    [Fact]
    public void AnAbsurdlyLongLinkIsRefused()
    {
        Assert.Null(Parse("mailto:a@example.com?body=" + new string('x', MailtoParser.MaxLength)));
    }

    [Fact]
    public void ALaunchCarriesTheLinkAsAnArgument()
    {
        var draft = MailtoParser.FromArguments(["--theme", "dark", "\"mailto:a@example.com?subject=Hi\""]);
        Assert.Equal("Hi", draft!.Subject);
        Assert.Null(MailtoParser.FromArguments(["--fixtures"]));
        Assert.Null(MailtoParser.FromArguments([]));
    }

    [Fact]
    public void AnActivationCommandLineIsSplitWithQuotes()
    {
        Assert.Equal(["a@example.com"], MailtoParser.FromCommandLine("copera-mail.exe --size 1280x800 mailto:a@example.com")!.To);
        Assert.Equal("Two words", MailtoParser.FromCommandLine("\"mailto:a@example.com?subject=Two words\"")!.Subject);
        Assert.Null(MailtoParser.FromCommandLine("--fixtures"));
        Assert.Null(MailtoParser.FromCommandLine(null));
    }

    [Fact]
    public void TheBodyBecomesEscapedParagraphs()
    {
        Assert.Equal("<p>One<br>two</p><p>Three &lt;b&gt; &amp; four</p>", MailtoParser.BodyHtml("One\ntwo\n\nThree <b> & four"));
    }

    [Fact]
    public void TheRegistrationWritesOnlyPerUserKeys()
    {
        var entries = MailtoRegistration.Entries(@"C:\Users\lia\AppData\Local\copera-mail\current\copera-mail.exe");
        Assert.All(entries, entry => Assert.StartsWith("Software\\", entry.KeyPath, StringComparison.Ordinal));
        Assert.Contains(entries, entry => entry.KeyPath == @"Software\Copera Mail\Capabilities\URLAssociations" && entry.Name == "mailto" && entry.Value == "copera-mail.mailto");
        var command = Assert.Single(entries, entry => entry.KeyPath.EndsWith(@"shell\open\command", StringComparison.Ordinal));
        Assert.Equal("\"C:\\Users\\lia\\AppData\\Local\\copera-mail\\current\\copera-mail.exe\" \"%1\"", command.Value);
        Assert.Contains(entries, entry => entry.KeyPath == MailtoRegistration.RegisteredApplicationsKey && entry.Value == MailtoRegistration.CapabilitiesKey);
        Assert.Equal([@"Software\Classes\copera-mail.mailto", @"Software\Copera Mail"], MailtoRegistration.RemovableKeys);
        Assert.Throws<ArgumentException>(() => MailtoRegistration.Entries(" "));
    }
}
