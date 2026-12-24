using System.Globalization;
using System.Text;

namespace GNative.Core.Mime;

/// <summary>The basic fields of an iCalendar invite: title, when, organizer (RFC 5545, first <c>VEVENT</c> only).</summary>
public sealed record CalendarInvite
{
    public string? Method { get; init; }

    public string? Uid { get; init; }

    public string? Title { get; init; }

    public DateTimeOffset? Start { get; init; }

    public DateTimeOffset? End { get; init; }

    /// <summary><c>VALUE=DATE</c>: the event has no time of day.</summary>
    public bool IsAllDay { get; init; }

    public string? Location { get; init; }

    public string? Details { get; init; }

    public Mailbox? Organizer { get; init; }

    public IReadOnlyList<Mailbox> Attendees { get; init; } = [];

    /// <summary>Reads the text; null when it has no <c>VEVENT</c>.</summary>
    public static CalendarInvite? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var invite = new CalendarInvite();
        var attendees = new List<Mailbox>();
        var inEvent = false;
        var sawEvent = false;
        foreach (var line in Unfold(text))
        {
            var upper = line.ToUpperInvariant();
            if (upper == "BEGIN:VEVENT")
            {
                if (sawEvent)
                {
                    break;
                }

                inEvent = true;
                sawEvent = true;
                continue;
            }

            if (upper == "END:VEVENT")
            {
                inEvent = false;
                continue;
            }

            if (ReadProperty(line) is not { } property)
            {
                continue;
            }

            if (property.Name == "METHOD" && !inEvent)
            {
                invite = invite with { Method = property.Value.ToUpperInvariant() };
                continue;
            }

            if (!inEvent)
            {
                continue;
            }

            invite = Apply(invite, property, attendees);
        }

        return sawEvent ? invite with { Attendees = attendees } : null;
    }

    private static CalendarInvite Apply(CalendarInvite invite, Property property, List<Mailbox> attendees)
    {
        switch (property.Name)
        {
            case "UID":
                return invite with { Uid = property.Value };
            case "SUMMARY":
                return invite with { Title = Unescape(property.Value) };
            case "LOCATION":
                return invite with { Location = Unescape(property.Value) };
            case "DESCRIPTION":
                return invite with { Details = Unescape(property.Value) };
            case "DTSTART":
                var (start, allDay) = ReadDate(property);
                return invite with { Start = start, IsAllDay = allDay };
            case "DTEND":
                return invite with { End = ReadDate(property).Date };
            case "ORGANIZER":
                return invite with { Organizer = ReadMailbox(property) };
            case "ATTENDEE":
                if (ReadMailbox(property) is { } attendee)
                {
                    attendees.Add(attendee);
                }

                return invite;
            default:
                return invite;
        }
    }

    internal sealed record Property(string Name, Dictionary<string, string> Params, string Value);

    /// <summary>Joins continuation lines (a line starting with space or tab continues the previous one).</summary>
    internal static List<string> Unfold(string text)
    {
        var lines = new List<string>();
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var raw in TextUtil.SplitNonEmpty(normalized, '\n'))
        {
            if ((raw[0] == ' ' || raw[0] == '\t') && lines.Count > 0)
            {
                lines[^1] += raw[1..];
            }
            else
            {
                lines.Add(raw);
            }
        }

        return lines;
    }

    internal static Property? ReadProperty(string line)
    {
        var quoted = false;
        var colon = -1;
        for (var index = 0; index < line.Length; index++)
        {
            var c = line[index];
            if (c == '"')
            {
                quoted = !quoted;
            }

            if (c == ':' && !quoted)
            {
                colon = index;
                break;
            }
        }

        if (colon < 0)
        {
            return null;
        }

        var head = HeaderCodec.SplitTopLevel(line[..colon], ';');
        var name = head[0].ToUpperInvariant();
        if (name.Length == 0)
        {
            return null;
        }

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var piece in head.Skip(1))
        {
            var equals = piece.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                continue;
            }

            parameters[piece[..equals].ToUpperInvariant()] = piece[(equals + 1)..].Trim('"');
        }

        return new Property(name, parameters, line[(colon + 1)..]);
    }

    internal static string Unescape(string text)
    {
        var output = new StringBuilder();
        var escaped = false;
        foreach (var c in text)
        {
            if (escaped)
            {
                output.Append(c is 'n' or 'N' ? '\n' : c);
                escaped = false;
            }
            else if (c == '\\')
            {
                escaped = true;
            }
            else
            {
                output.Append(c);
            }
        }

        return output.ToString();
    }

    internal static (DateTimeOffset? Date, bool AllDay) ReadDate(Property property)
    {
        var value = TextUtil.TrimHorizontal(property.Value);
        var digits = new string(value.Where(c => char.IsNumber(c) || c == 'T' || c == 'Z').ToArray());
        var allDay = (property.Params.TryGetValue("VALUE", out var kind) && kind.Equals("DATE", StringComparison.OrdinalIgnoreCase))
            || digits.Length == 8;
        var zone = TimeZoneInfo.Utc;
        if (!allDay && !value.EndsWith('Z'))
        {
            // A floating time or a TZID: the TZID wins; floating falls back to the device zone.
            zone = TimeZoneInfo.Local;
            if (property.Params.TryGetValue("TZID", out var tzid))
            {
                try
                {
                    zone = TimeZoneInfo.FindSystemTimeZoneById(tzid);
                }
                catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
                {
                    zone = TimeZoneInfo.Local;
                }
            }
        }

        var numbers = new string(digits.Where(char.IsNumber).ToArray());
        if (numbers.Length < 8
            || !TryNumber(numbers, 0, 4, out var year) || !TryNumber(numbers, 4, 2, out var month) || !TryNumber(numbers, 6, 2, out var day))
        {
            return (null, allDay);
        }

        var hour = 0;
        var minute = 0;
        var second = 0;
        if (!allDay && numbers.Length >= 12)
        {
            _ = TryNumber(numbers, 8, 2, out hour);
            _ = TryNumber(numbers, 10, 2, out minute);
            if (numbers.Length >= 14)
            {
                _ = TryNumber(numbers, 12, 2, out second);
            }
        }

        try
        {
            var local = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Unspecified)
                .AddMonths(month - 1).AddDays(day - 1).AddHours(hour).AddMinutes(minute).AddSeconds(second);
            if (month is < 1 or > 12 || day < 1)
            {
                return (null, allDay);
            }

            var offset = zone.IsInvalidTime(local) ? zone.GetUtcOffset(local.AddHours(-1)) : zone.GetUtcOffset(local);
            return (new DateTimeOffset(local, offset), allDay);
        }
        catch (ArgumentException)
        {
            return (null, allDay);
        }
    }

    private static bool TryNumber(string text, int start, int length, out int value) =>
        int.TryParse(text.AsSpan(start, length), NumberStyles.None, CultureInfo.InvariantCulture, out value);

    internal static Mailbox? ReadMailbox(Property property)
    {
        var address = TextUtil.TrimHorizontal(property.Value);
        if (address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            address = address[7..];
        }

        if (!address.Contains('@', StringComparison.Ordinal))
        {
            return null;
        }

        return new Mailbox(property.Params.GetValueOrDefault("CN") ?? string.Empty, address);
    }
}
