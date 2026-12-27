using System.Globalization;

namespace GNative.Core.Mime;

/// <summary>One authentication verdict (SPF, DKIM or DMARC) read from Gmail's <c>Authentication-Results</c> header.</summary>
/// <param name="Verdict">Upper-case result: <c>PASS</c>, <c>FAIL</c>, <c>SOFTFAIL</c>, <c>NEUTRAL</c>, <c>NONE</c>, <c>TEMPERROR</c>, <c>PERMERROR</c>...</param>
/// <param name="Ip">The connecting IP (SPF).</param>
/// <param name="Domain">The signing or envelope domain (DKIM <c>d=</c>, SPF <c>smtp.mailfrom</c>).</param>
public sealed record AuthVerdict(string Verdict, string? Ip = null, string? Domain = null)
{
    public bool IsPass => Verdict == "PASS";

    public bool IsFailure => Verdict is "FAIL" or "SOFTFAIL" or "TEMPERROR" or "PERMERROR";
}

/// <summary>The summary at the top of "Show Original": the headers Gmail shows plus SPF, DKIM and DMARC (port of GNMime/OriginalSummary.swift).</summary>
public sealed record OriginalSummary
{
    public string? MessageId { get; init; }

    /// <summary>The <c>Date</c> header.</summary>
    public MessageDate? Date { get; init; }

    /// <summary>Seconds between the <c>Date</c> header and the top <c>Received</c> stamp; null when either is missing or the result is negative.</summary>
    public int? DeliveredAfterSeconds { get; init; }

    public string? From { get; init; }

    public string? To { get; init; }

    public string? Subject { get; init; }

    public AuthVerdict? Spf { get; init; }

    public AuthVerdict? Dkim { get; init; }

    public AuthVerdict? Dmarc { get; init; }

    /// <summary>Reads the header block of <paramref name="raw"/>. Never fails: a field it can't read is null.</summary>
    public static OriginalSummary Parse(byte[] raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        var headers = RawParser.ReadHeaders(raw, 0, raw.Length).Fields;

        string? Text(string name)
        {
            var values = headers.All(name)
                .Select(v => HeaderCodec.CollapseWhitespace(HeaderCodec.DecodeEncodedWords(HeaderCodec.Unfold(v))))
                .Where(v => v.Length > 0)
                .ToList();
            return values.Count == 0 ? null : string.Join(", ", values);
        }

        var date = headers.First("Date") is { } dateValue ? HeaderCodec.ParseDate(HeaderCodec.Unfold(dateValue)) : null;
        int? delay = null;
        if (date is { } sent && headers.First("Received") is { } received && ReceivedDate(received) is { } stamp)
        {
            var seconds = stamp.Unix - sent.Unix;
            delay = seconds >= 0 ? (int)Math.Min(seconds, int.MaxValue) : null;
        }

        var from = Text("From");
        var fromDomain = from is not null && Mailbox.ParseList(from) is { Count: > 0 } mailboxes ? mailboxes[0].Domain : null;
        var auth = AuthenticationResults.Parse(headers.All("Authentication-Results"), fromDomain);
        var messageId = headers.First("Message-ID") is { } id ? HeaderCodec.CollapseWhitespace(HeaderCodec.Unfold(id)) : null;
        return new OriginalSummary
        {
            MessageId = string.IsNullOrEmpty(messageId) ? null : messageId,
            Date = date,
            DeliveredAfterSeconds = delay,
            From = from,
            To = Text("To"),
            Subject = Text("Subject"),
            Spf = auth.Spf,
            Dkim = auth.Dkim,
            Dmarc = auth.Dmarc,
        };
    }

    /// <summary>"Dec 27, 2026, 8:30 AM (Delivered after 3 seconds)" in <paramref name="zone"/>; null without a valid <c>Date</c>.</summary>
    public string? CreatedAt(TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (Date is not { } date)
        {
            return null;
        }

        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(date.Unix), zone);
        var text = local.ToString("MMM d, yyyy, h:mm tt", CultureInfo.InvariantCulture);
        return DeliveredAfterSeconds is { } delay ? text + " (Delivered after " + Duration(delay) + ")" : text;
    }

    /// <summary>"3 seconds", "1 minute", "2 hours", "4 days".</summary>
    public static string Duration(int seconds)
    {
        static string Unit(int value, string name) => value.ToString(CultureInfo.InvariantCulture) + " " + name + (value == 1 ? string.Empty : "s");
        return seconds switch
        {
            < 60 => Unit(seconds, "second"),
            < 3_600 => Unit(seconds / 60, "minute"),
            < 86_400 => Unit(seconds / 3_600, "hour"),
            _ => Unit(seconds / 86_400, "day"),
        };
    }

    /// <summary><c>&lt;subject&gt;.eml</c> without characters Windows file names reject or control characters.</summary>
    public static string DownloadFileName(string subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var invalid = "<>:\"/\\|?*";
        var cleaned = new string([.. subject.Select(c => invalid.Contains(c, StringComparison.Ordinal) || char.IsControl(c) ? ' ' : c)]);
        var words = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var name = string.Join(' ', words);
        if (name.Length > 120)
        {
            name = name[..120].TrimEnd();
        }

        name = name.TrimEnd('.', ' ');
        return (name.Length == 0 ? "message" : name) + ".eml";
    }

    /// <summary>The timestamp after the last <c>;</c> of a <c>Received</c> header.</summary>
    private static MessageDate? ReceivedDate(string value)
    {
        var semicolon = value.LastIndexOf(';');
        return semicolon < 0 ? null : HeaderCodec.ParseDate(HeaderCodec.Unfold(value[(semicolon + 1)..]));
    }
}

/// <summary>Gmail's <c>Authentication-Results</c> header (RFC 8601).</summary>
internal static class AuthenticationResults
{
    private sealed record Entry(string Method, string Result, string Comment, Dictionary<string, string> Properties);

    public static (AuthVerdict? Spf, AuthVerdict? Dkim, AuthVerdict? Dmarc) Parse(IReadOnlyList<string> values, string? fromDomain)
    {
        // The topmost header added by Gmail's own servers; headers from other hops are not trusted.
        var value = values.FirstOrDefault(IsGmail);
        if (value is null)
        {
            return (null, null, null);
        }

        var entries = Segments(HeaderCodec.Unfold(value)).Skip(1).Select(ToEntry).OfType<Entry>().ToList();
        AuthVerdict? spf = null;
        if (entries.FirstOrDefault(e => e.Method == "spf") is { } spfEntry)
        {
            spf = new AuthVerdict(
                spfEntry.Result.ToUpperInvariant(),
                IpIn(spfEntry.Comment) ?? spfEntry.Properties.GetValueOrDefault("smtp.client-ip"),
                MailDomain(spfEntry.Properties.GetValueOrDefault("smtp.mailfrom")));
        }

        var dmarc = entries.FirstOrDefault(e => e.Method == "dmarc") is { } dmarcEntry ? new AuthVerdict(dmarcEntry.Result.ToUpperInvariant()) : null;
        return (spf, Dkim([.. entries.Where(e => e.Method == "dkim")], fromDomain), dmarc);
    }

    private static bool IsGmail(string value)
    {
        var id = HeaderCodec.Unfold(value).Split(';', 2)[0].Trim().ToLowerInvariant();
        return id.StartsWith("mx.google.com", StringComparison.Ordinal);
    }

    /// <summary>With several signatures: an aligned pass, then any pass, then the first one.</summary>
    private static AuthVerdict? Dkim(List<Entry> entries, string? fromDomain)
    {
        var verdicts = entries
            .Select(e => new AuthVerdict(e.Result.ToUpperInvariant(), null, MailDomain(e.Properties.GetValueOrDefault("header.d") ?? e.Properties.GetValueOrDefault("header.i"))))
            .ToList();
        var passes = verdicts.Where(v => v.IsPass).ToList();
        if (fromDomain?.ToLowerInvariant() is { } from
            && passes.FirstOrDefault(v => v.Domain?.ToLowerInvariant() is { } d
                && (d == from || from.EndsWith("." + d, StringComparison.Ordinal) || d.EndsWith("." + from, StringComparison.Ordinal))) is { } aligned)
        {
            return aligned;
        }

        return passes.FirstOrDefault() ?? verdicts.FirstOrDefault();
    }

    /// <summary>Splits at <c>;</c> outside comments and quotes.</summary>
    private static List<string> Segments(string value)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        var depth = 0;
        var quoted = false;
        foreach (var c in value)
        {
            if (quoted)
            {
                if (c == '"')
                {
                    quoted = false;
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (c == ';' && depth == 0)
            {
                result.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        result.Add(current.ToString());
        return result;
    }

    /// <summary><c>method=result (comment) key=value ...</c></summary>
    private static Entry? ToEntry(string segment)
    {
        var body = new System.Text.StringBuilder();
        var comment = new System.Text.StringBuilder();
        var depth = 0;
        foreach (var c in segment)
        {
            if (c == '(')
            {
                depth++;
                if (depth > 1)
                {
                    comment.Append(c);
                }
            }
            else if (c == ')' && depth > 0)
            {
                depth--;
                comment.Append(depth > 0 ? c : ' ');
            }
            else if (depth > 0)
            {
                comment.Append(c);
            }
            else
            {
                body.Append(c);
            }
        }

        var tokens = body.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0 || tokens[0].IndexOf('=', StringComparison.Ordinal) is not (> -1 and var equals))
        {
            return null;
        }

        var method = tokens[0][..equals].ToLowerInvariant();
        var result = tokens[0][(equals + 1)..].ToLowerInvariant();
        if (method.Length == 0 || result.Length == 0)
        {
            return null;
        }

        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var token in tokens.Skip(1))
        {
            var split = token.IndexOf('=', StringComparison.Ordinal);
            if (split < 0)
            {
                continue;
            }

            _ = properties.TryAdd(token[..split].ToLowerInvariant(), token[(split + 1)..].Trim('"'));
        }

        return new Entry(method, result, comment.ToString(), properties);
    }

    /// <summary>The first IPv4 or IPv6 literal in an SPF comment, e.g. "domain of a@example.com designates 192.0.2.41 as permitted sender".</summary>
    private static string? IpIn(string comment)
    {
        foreach (var word in comment.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var token = word.Trim('[', ']', '(', ')', ',', ';');
            if (token.Length == 0 || !token.All(c => char.IsAsciiHexDigit(c) || c is '.' or ':'))
            {
                continue;
            }

            var dots = token.Count(c => c == '.');
            var colons = token.Count(c => c == ':');
            if ((dots == 3 && colons == 0 && token.All(c => char.IsAsciiDigit(c) || c == '.')) || colons >= 2)
            {
                return token;
            }
        }

        return null;
    }

    /// <summary><c>user@example.com</c>, <c>@example.com</c> or <c>example.com</c> to <c>example.com</c>.</summary>
    private static string? MailDomain(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var at = value.LastIndexOf('@');
        var domain = at >= 0 ? value[(at + 1)..] : value;
        return domain.Length == 0 ? null : domain.ToLowerInvariant();
    }
}
