using System.Globalization;
using System.Text.RegularExpressions;
using GNative.Core.Model;

namespace GNative.Desktop.Composer;

/// <summary>Local-time helpers: dates in a given zone, built from a day and an hour.</summary>
internal static class ZoneTime
{
    public static DateTime Local(DateTimeOffset date, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(date, zone).DateTime;

    /// <summary>The instant at <paramref name="hour"/> o'clock on the local day of <paramref name="day"/>.</summary>
    public static DateTimeOffset At(DateTime day, int hour, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(day.Date.AddHours(hour), DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}

/// <summary>Recipients, subject and quote of replies and forwards. Pure functions.</summary>
public static class ComposerReply
{
    /// <summary>
    /// To and Cc of a reply. <paramref name="me"/> is every address of the account (lower case): the user never writes to
    /// themselves, and answering one's own message goes to the people it was sent to.
    /// </summary>
    public static (IReadOnlyList<EmailAddress> To, IReadOnlyList<EmailAddress> Cc) Recipients(ComposerMode mode, ReplySource source, ISet<string> me)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(me);
        if (!mode.IsReply())
        {
            return ([], []);
        }

        bool IsMe(EmailAddress address) => me.Contains(address.Email.ToLowerInvariant());
        var origin = source.ReplyTo ?? source.Sender;
        var to = IsMe(source.Sender) ? source.To.Where(address => !IsMe(address)).ToList() : [origin];
        if (to.Count == 0)
        {
            to = [origin];
        }

        if (mode != ComposerMode.ReplyAll)
        {
            return (Unique(to), []);
        }

        var taken = to.Select(address => address.Id()).ToHashSet(StringComparer.Ordinal);
        var cc = Unique(source.To.Concat(source.Cc).Where(address => !IsMe(address) && !taken.Contains(address.Id())));
        return (Unique(to), cc);
    }

    private static List<EmailAddress> Unique(IEnumerable<EmailAddress> list)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. list.Where(address => seen.Add(address.Id()))];
    }

    /// <summary>"Re: x" / "Fwd: x"; an existing prefix is not doubled.</summary>
    public static string Subject(ComposerMode mode, string original)
    {
        ArgumentNullException.ThrowIfNull(original);
        var trimmed = original.Trim(' ', '\t');
        return mode switch
        {
            ComposerMode.New => trimmed,
            ComposerMode.Reply or ComposerMode.ReplyAll => HasPrefix(trimmed, "re:") ? trimmed : $"Re: {trimmed}",
            _ => HasPrefix(trimmed, "fwd:", "fw:") ? trimmed : $"Fwd: {trimmed}",
        };
    }

    private static bool HasPrefix(string text, params string[] prefixes) =>
        prefixes.Any(prefix => text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The editor HTML of the quoted message: an empty first line, then the gmail_quote block (the editor and the serializer
    /// already know this shape).
    /// </summary>
    public static string QuoteHtml(ComposerMode mode, ReplySource source, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (mode == ComposerMode.New)
        {
            return string.Empty;
        }

        var content = source.Html ?? "<div>" + Escape(source.PlainText).Replace("\n", "<br>", StringComparison.Ordinal) + "</div>";
        var date = ZoneTime.Local(source.Date, zone).ToString("ddd, MMM d 'at' HH:mm", CultureInfo.InvariantCulture);
        if (mode == ComposerMode.Forward)
        {
            var headers = string.Join(
                "<br>",
                $"From: {Escape(source.Sender.Formatted())}",
                $"Date: {date}",
                $"Subject: {Escape(source.Subject)}",
                $"To: {Escape(string.Join(", ", source.To.Select(address => address.Formatted())))}");
            return "<div><br></div><div class=\"gmail_quote gmail_quote_container\"><div dir=\"ltr\" class=\"gmail_attr\">" +
                $"---------- Forwarded message ---------<br>{headers}<br></div><br>{content}</div>";
        }

        var attribution = $"On {date}, {Escape(source.Sender.Formatted())} wrote:";
        return "<div><br></div><div class=\"gmail_quote gmail_quote_container\"><div dir=\"ltr\" class=\"gmail_attr\">" +
            $"{attribution}<br></div><blockquote class=\"gmail_quote\">{content}</blockquote></div>";
    }

    public static string Escape(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
    }
}

/// <summary>The {{ name }} variables of templates, with {{ name | default }} (the Mimestream syntax the legacy app read).</summary>
public static partial class ComposerTemplates
{
    public sealed record Context(DateTimeOffset Now, TimeZoneInfo Zone)
    {
        public EmailAddress? Recipient { get; init; }

        public EmailAddress? From { get; init; }

        public string? ParentSubject { get; init; }

        public IReadOnlyDictionary<string, string> Custom { get; init; } = new Dictionary<string, string>();
    }

    /// <summary>Replaces the variables; unknown ones stay as written, known ones without a value become their default (or nothing).</summary>
    public static string Expand(string text, Context context, bool html = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(context);
        if (!text.Contains("{{", StringComparison.Ordinal))
        {
            return text;
        }

        return Variable().Replace(text, match =>
        {
            var name = match.Groups[1].Value;
            var fallback = match.Groups[2].Success ? match.Groups[2].Value : string.Empty;
            if (!TryValue(name, context, out var known))
            {
                return match.Value;
            }

            var result = string.IsNullOrEmpty(known) ? fallback : known;
            return html ? ComposerReply.Escape(result) : result;
        });
    }

    /// <summary>False: not a variable. True with a null value: a variable with no value now.</summary>
    private static bool TryValue(string name, Context context, out string? value)
    {
        value = null;
        static bool Person(EmailAddress? address, string field, out string? result)
        {
            result = null;
            switch (field)
            {
                case "first_name":
                    result = address?.FirstName();
                    return true;
                case "last_name":
                    result = address?.LastName();
                    return true;
                case "full_name":
                    result = address?.DisplayName();
                    return true;
                case "email_address":
                    result = address?.Email;
                    return true;
                default:
                    return false;
            }
        }

        if (name.StartsWith("recipient.", StringComparison.Ordinal))
        {
            return Person(context.Recipient, name[10..], out value);
        }

        if (name.StartsWith("from.", StringComparison.Ordinal))
        {
            return Person(context.From, name[5..], out value);
        }

        if (name == "parent_message.subject")
        {
            value = context.ParentSubject;
            return true;
        }

        if (name.StartsWith("custom.", StringComparison.Ordinal))
        {
            value = context.Custom.GetValueOrDefault(name[7..]);
            return true;
        }

        if (name.StartsWith("now.", StringComparison.Ordinal))
        {
            var format = name switch
            {
                "now.date_long" => "MMMM d, yyyy",
                "now.date_medium" => "MMM d, yyyy",
                "now.date_short" => "M/d/yy",
                "now.time_short" => "HH:mm",
                "now.time_medium" => "HH:mm:ss",
                _ => null,
            };
            if (format is null)
            {
                return false;
            }

            value = ZoneTime.Local(context.Now, context.Zone).ToString(format, CultureInfo.InvariantCulture);
            return true;
        }

        return false;
    }

    [GeneratedRegex(@"\{\{\s*([A-Za-z_.]+)\s*(?:\|\s*([^}]*?))?\s*\}\}", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Variable();
}

/// <summary>A preset of "Send Later".</summary>
public sealed record SendLaterPreset(string Title, DateTimeOffset Date)
{
    public string Id => Title;

    /// <summary>
    /// Tomorrow morning (08:00), tomorrow afternoon (13:00) and the next Monday morning (08:00); presets already past or closer
    /// than a minute are dropped, and Monday is not offered when it is tomorrow.
    /// </summary>
    public static IReadOnlyList<SendLaterPreset> Presets(DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var today = ZoneTime.Local(now, zone).Date;
        var tomorrow = today.AddDays(1);
        var result = new List<SendLaterPreset>
        {
            new("Tomorrow morning", ZoneTime.At(tomorrow, 8, zone)),
            new("Tomorrow afternoon", ZoneTime.At(tomorrow, 13, zone)),
        };
        var ahead = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        var monday = today.AddDays(ahead == 0 ? 7 : ahead);
        if (monday != tomorrow)
        {
            result.Add(new SendLaterPreset("Monday morning", ZoneTime.At(monday, 8, zone)));
        }

        return [.. result.Where(preset => (preset.Date - now).TotalSeconds >= 60)];
    }
}
