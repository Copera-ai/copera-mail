using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>Port of Swift <c>NavigationPolicyTests</c> (the table of cases also lives in <c>shared/vectors/web-navigation.json</c>).</summary>
public sealed class NavigationPolicyTests
{
    [Fact]
    public void OurSchemeLoadsDocumentsOnlyAsNonUserNavigation()
    {
        Assert.Equal(NavigationDecision.Allow, NavigationPolicy.Decide("x-gn://app/t/1/m/0?r=2", NavigationKind.Other));
        Assert.Equal(NavigationDecision.Allow, NavigationPolicy.Decide("x-gn://app/t/1", NavigationKind.Other));
        foreach (var url in new[] { "x-gn://app/t/1/c/0/logo", "x-gn://app/r/thread.css", "x-gn://app/x", "x-gn://evil/t/1/m/0" })
        {
            Assert.Equal(NavigationDecision.Cancel, NavigationPolicy.Decide(url, NavigationKind.Other));
        }

        foreach (var kind in new[] { NavigationKind.LinkActivated, NavigationKind.FormSubmitted, NavigationKind.BackForward, NavigationKind.Reload, NavigationKind.FormResubmitted })
        {
            Assert.Equal(NavigationDecision.Cancel, NavigationPolicy.Decide("x-gn://app/t/1/m/1", kind));
        }
    }

    [Fact]
    public void ClickedWebLinksOpenInTheBrowser()
    {
        Assert.Equal(
            NavigationDecision.OpenExternally("https://example.com/a?b=1"),
            NavigationPolicy.Decide("https://example.com/a?b=1", NavigationKind.LinkActivated));
        Assert.Equal(NavigationDecision.OpenExternally("HTTP://example.com"), NavigationPolicy.Decide("HTTP://example.com", NavigationKind.LinkActivated));
        Assert.Equal(NavigationDecision.OpenExternally("tel:+5500000000"), NavigationPolicy.Decide("tel:+5500000000", NavigationKind.LinkActivated));
    }

    [Fact]
    public void MailtoGoesToTheComposer()
    {
        Assert.Equal(
            NavigationDecision.Mailto("mailto:ana@example.com?subject=hi"),
            NavigationPolicy.Decide("mailto:ana@example.com?subject=hi", NavigationKind.LinkActivated));
    }

    [Fact]
    public void AutomaticNavigationsToTheWebAreCancelled()
    {
        foreach (var url in new[] { "https://evil.test/", "http://evil.test/", "mailto:a@b.example", "tel:1" })
        {
            Assert.Equal(NavigationDecision.Cancel, NavigationPolicy.Decide(url, NavigationKind.Other));
        }

        Assert.Equal(NavigationDecision.Cancel, NavigationPolicy.Decide("https://evil.test/", NavigationKind.FormSubmitted));
    }

    [Fact]
    public void DangerousSchemesAreCancelledEvenWhenClicked()
    {
        var urls = new[]
        {
            "javascript:alert(1)", "JaVaScRiPt:alert(1)", "data:text/html,<b>x</b>", "file:///etc/hosts", "ftp://x.test/",
            "blob:x-gn://app/1", "vbscript:x", "ms-settings:privacy", "x-apple.systempreferences:com.apple.preference.security",
            "smb://x.test/share", "facetime://x", string.Empty, "no scheme", "://",
        };
        foreach (var url in urls)
        {
            Assert.Equal(NavigationDecision.Cancel, NavigationPolicy.Decide(url, NavigationKind.LinkActivated));
        }
    }

    [Fact]
    public void AboutBlankOnlyForInternalLoads()
    {
        Assert.Equal(NavigationDecision.Allow, NavigationPolicy.Decide("about:blank", NavigationKind.Other));
        Assert.Equal(NavigationDecision.Cancel, NavigationPolicy.Decide("about:blank", NavigationKind.LinkActivated));
        Assert.Equal(NavigationDecision.Cancel, NavigationPolicy.Decide("about:srcdoc", NavigationKind.Other));
    }

    [Fact]
    public void SchemeParsingIsStrict()
    {
        Assert.Equal("https", NavigationPolicy.Scheme("HTTPS://x"));
        Assert.Equal("mailto", NavigationPolicy.Scheme("  mailto:a"));
        foreach (var bad in new[] { string.Empty, ":x", "1http://x", "ht tp://x", "http//x", "h\ttp://x" })
        {
            Assert.Null(NavigationPolicy.Scheme(bad));
        }
    }
}
