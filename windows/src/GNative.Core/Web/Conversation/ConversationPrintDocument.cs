using System.Globalization;
using System.Text;

namespace GNative.Core.Web;

/// <summary>
/// The conversation as one printable page: subject, then each message with its header, body and attachment names. Images that are
/// not embedded never load (the page's policy allows only <c>data:</c>), so printing makes no network request. Quoted text is left
/// out.
/// </summary>
public static class ConversationPrintDocument
{
    public static string Html(ConversationContent content, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        var timeZone = zone ?? TimeZoneInfo.Local;
        var culture = CultureInfo.InvariantCulture;
        var body = new StringBuilder();
        body.Append("<h1>").Append(WebText.Escape(content.Subject)).Append("</h1>");
        body.Append("<p class=\"meta\">").Append(WebText.Escape(content.AccountName)).Append(" · ").Append(content.Messages.Count.ToString(culture))
            .Append(" message").Append(content.Messages.Count == 1 ? string.Empty : "s").Append("</p>");
        foreach (var message in content.Messages)
        {
            body.Append("<section><header>");
            body.Append("<div class=\"from\"><b>").Append(WebText.Escape(message.Sender.Name.Length == 0 ? message.Sender.Email : message.Sender.Name)).Append("</b> ");
            body.Append("&lt;").Append(WebText.Escape(message.Sender.Email)).Append("&gt;</div>");
            var recipients = message.To.Concat(message.Cc).Select(person => person.Name.Length == 0 ? person.Email : person.Name).ToList();
            if (recipients.Count > 0)
            {
                body.Append("<div class=\"meta\">to ").Append(WebText.Escape(string.Join(", ", recipients))).Append("</div>");
            }

            var date = TimeZoneInfo.ConvertTime(message.Date, timeZone).ToString("ddd, MMM d, yyyy 'at' HH:mm", culture);
            body.Append("<div class=\"meta\">").Append(WebText.Escape(date)).Append("</div></header>");
            body.Append("<div class=\"body\">").Append(BodyHtml(message)).Append("</div>");
            if (message.Attachments.Count > 0)
            {
                var names = string.Join(", ", message.Attachments.Select(attachment => $"{WebText.Escape(attachment.Filename)} ({attachment.SizeText})"));
                body.Append("<p class=\"meta\">Attachments: ").Append(names).Append("</p>");
            }

            body.Append("</section>");
        }

        return string.Join(
            "\n",
            "<!doctype html><html><head><meta charset=\"utf-8\">",
            "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'\">",
            "<style>",
            "body { font: 13px \"Segoe UI\", system-ui, Arial, sans-serif; color: #111; margin: 0; }",
            "h1 { font-size: 20px; margin: 0 0 4px; }",
            "section { border-top: 1px solid #ccc; padding: 12px 0; page-break-inside: auto; }",
            ".meta { color: #666; font-size: 11px; margin: 2px 0; }",
            ".body { margin-top: 10px; overflow-wrap: anywhere; }",
            ".body img { max-width: 100%; height: auto; }",
            "pre { white-space: pre-wrap; font: inherit; margin: 0; }",
            "</style></head><body>" + body + "</body></html>");
    }

    internal static string BodyHtml(ConversationMessage message)
    {
        if (!string.IsNullOrEmpty(message.Html))
        {
            return CidRewriter.Rewrite(message.Html, id =>
                message.Inline.TryGetValue(id, out var resource)
                    ? $"data:{resource.MimeType};base64,{Convert.ToBase64String(resource.Data.Span)}"
                    : null);
        }

        return $"<pre>{WebText.Escape(message.PlainText)}</pre>";
    }
}
