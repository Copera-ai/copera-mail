using System.Globalization;
using System.Text;

namespace GNative.Core.Mime;

/// <summary>Where the signature goes relative to the quoted text.</summary>
public enum SignaturePlacement
{
    AfterQuote,
    BeforeQuote,
}

/// <summary>A signature to put in an outgoing message.</summary>
public sealed record Signature
{
    /// <summary>After the quote, with the <c>-- </c> line (Gmail's default).</summary>
    public Signature(string html)
    {
        Html = html;
    }

    public string Html { get; init; }

    public string? Text { get; init; }

    public SignaturePlacement Placement { get; init; } = SignaturePlacement.AfterQuote;

    /// <summary>The <c>-- </c> line before the signature.</summary>
    public bool Dashes { get; init; } = true;

    /// <summary>Before the quote and without the <c>-- </c> line.</summary>
    public static Signature BeforeQuote(string html) =>
        new(html) { Placement = SignaturePlacement.BeforeQuote, Dashes = false };
}

/// <summary>Headers of a forwarded message, as the forward banner shows them.</summary>
/// <param name="From">The original sender.</param>
/// <param name="Date">The date text, already formatted.</param>
/// <param name="Subject">The original subject.</param>
/// <param name="To">The original recipients.</param>
/// <param name="Cc">The original copied recipients.</param>
public sealed record ForwardHeader(Mailbox? From, string? Date, string Subject, IReadOnlyList<Mailbox> To, IReadOnlyList<Mailbox> Cc);

/// <summary>Gmail's HTML for quotes, forwards and signatures; the markup is the same so other clients fold the quote.</summary>
public static class GmailHtml
{
    public const string QuoteStyle = "margin:0px 0px 0px 0.8ex;border-left:1px solid rgb(204,204,204);padding-left:1ex";

    public const string ForwardBanner = "---------- Forwarded message ---------";

    private static readonly string[] Months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    /// <summary><c>Name &amp;lt;&lt;a href="mailto:x"&gt;x&lt;/a&gt;&amp;gt;</c>, or only the <c>&amp;lt;...&amp;gt;</c> part when there is no name.</summary>
    public static string Mailbox(Mailbox mailbox)
    {
        ArgumentNullException.ThrowIfNull(mailbox);
        var link = $"&lt;<a href=\"mailto:{HtmlText.EscapeAttribute(mailbox.Address)}\">{HtmlText.EscapeText(mailbox.Address)}</a>&gt;";
        return mailbox.Name is { } name ? $"{HtmlText.EscapeText(name)} {link}" : link;
    }

    public static string Attribution(string? date, Mailbox from) =>
        date is null ? $"{Mailbox(from)} wrote:" : $"On {HtmlText.EscapeText(date)}, {Mailbox(from)} wrote:";

    public static string QuoteBlock(string attribution, string quoted) =>
        $"<div class=\"gmail_quote\"><div dir=\"ltr\" class=\"gmail_attr\">{attribution}<br></div>"
        + $"<blockquote class=\"gmail_quote\" style=\"{QuoteStyle}\">{quoted}</blockquote></div>";

    private static string MailboxList(IReadOnlyList<Mailbox> list) =>
        string.Join(", ", list.Select(m => $"<span dir=\"auto\">{Mailbox(m)}</span>"));

    /// <summary>The banner, the original headers and the original content, without a blockquote.</summary>
    public static string ForwardBlock(ForwardHeader header, string original)
    {
        ArgumentNullException.ThrowIfNull(header);
        var lines = new StringBuilder(ForwardBanner).Append("<br>");
        if (header.From is { } from)
        {
            string who;
            if (from.Name is { } name)
            {
                who = $"<strong class=\"gmail_sendername\" dir=\"auto\">{HtmlText.EscapeText(name)}</strong> "
                    + $"<span dir=\"auto\">&lt;<a href=\"mailto:{HtmlText.EscapeAttribute(from.Address)}\">"
                    + $"{HtmlText.EscapeText(from.Address)}</a>&gt;</span>";
            }
            else
            {
                who = $"<span dir=\"auto\">{Mailbox(from)}</span>";
            }

            lines.Append(CultureInfo.InvariantCulture, $"From: {who}<br>");
        }

        if (header.Date is { } date)
        {
            lines.Append(CultureInfo.InvariantCulture, $"Date: {HtmlText.EscapeText(date)}<br>");
        }

        lines.Append(CultureInfo.InvariantCulture, $"Subject: {HtmlText.EscapeText(header.Subject)}<br>");
        if (header.To.Count > 0)
        {
            lines.Append(CultureInfo.InvariantCulture, $"To: {MailboxList(header.To)}<br>");
        }

        if (header.Cc.Count > 0)
        {
            lines.Append(CultureInfo.InvariantCulture, $"Cc: {MailboxList(header.Cc)}<br>");
        }

        return $"<div class=\"gmail_quote\"><div dir=\"ltr\" class=\"gmail_attr\">{lines}</div><br><br>{original}</div>";
    }

    public static string SignatureBlock(Signature signature)
    {
        ArgumentNullException.ThrowIfNull(signature);
        var block = $"<div dir=\"ltr\" class=\"gmail_signature\" data-smartmail=\"gmail_signature\">{signature.Html}</div>";
        return signature.Dashes ? $"<div><br></div><span class=\"gmail_signature_prefix\">-- </span><br>{block}" : block;
    }

    /// <summary>
    /// <c>5 Dec 2025 at 07:05:00</c> in the zone <paramref name="utcOffsetSeconds"/> (the user's, not the sender's): no zero on the day,
    /// English month, 24 hours with seconds, no weekday. Out-of-range dates are clamped to years 1 to 9999.
    /// </summary>
    public static string FormatQuoteDate(long unix, int utcOffsetSeconds)
    {
        long local;
        try
        {
            local = checked(unix + utcOffsetSeconds);
        }
        catch (OverflowException)
        {
            local = unix < 0 ? long.MinValue : long.MaxValue;
        }

        local = Math.Min(Math.Max(local, -62_135_596_800L), 253_402_300_799L);
        var days = (int)FloorDivide(local, 86_400);
        var seconds = (int)(local - (days * 86_400L));
        var civil = HeaderCodec.CivilFromDays(days);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{civil.Day} {Months[civil.Month - 1]} {civil.Year} at {seconds / 3_600:D2}:{seconds % 3_600 / 60:D2}:{seconds % 60:D2}");
    }

    internal static long FloorDivide(long value, long divisor)
    {
        var quotient = value / divisor;
        return value % divisor != 0 && (value < 0) != (divisor < 0) ? quotient - 1 : quotient;
    }
}
