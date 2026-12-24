using System.Globalization;

namespace GNative.Core.Web;

/// <summary>Dates, sizes and short texts of the reader. Pure functions with the clock and time zone passed in.</summary>
public static class ConversationFormatting
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    /// <summary>"Today 09:12", "Thu 16:40", "Dec 2 10:14" (older than a week, or the future).</summary>
    public static string MessageDate(DateTimeOffset date, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = Local(date, zone);
        var today = Local(now, zone).Date;
        var time = TimeText(date, zone);
        if (local.Date == today)
        {
            return $"Today {time}";
        }

        if (local.Date == today.AddDays(-1))
        {
            return $"Yesterday {time}";
        }

        if (local >= today.AddDays(-6) && local < today)
        {
            return $"{local.ToString("ddd", Culture)} {time}";
        }

        return $"{local.ToString("MMM d", Culture)} {time}";
    }

    /// <summary>"Dec 2" for the ranges of "Show N earlier messages".</summary>
    public static string ShortDate(DateTimeOffset date, TimeZoneInfo zone) => Local(date, zone).ToString("MMM d", Culture);

    /// <summary>"Thursday" within the last week, else "Dec 2": the end of "3 messages since Thursday".</summary>
    public static string SinceText(DateTimeOffset date, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = Local(date, zone);
        var today = Local(now, zone).Date;
        if (local.Date == today)
        {
            return "today";
        }

        return local >= today.AddDays(-6) ? local.ToString("dddd", Culture) : local.ToString("MMM d", Culture);
    }

    /// <summary>"3 messages since Thursday"; empty for a single message.</summary>
    public static string MessageCountText(IReadOnlyList<ConversationMessage> messages, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count <= 1)
        {
            return string.Empty;
        }

        var first = messages.Min(message => message.Date);
        return $"{messages.Count} messages since {SinceText(first, now, zone)}";
    }

    /// <summary>"Snoozed until Mon, Dec 21 at 08:00".</summary>
    public static string SnoozeText(DateTimeOffset date, TimeZoneInfo zone) =>
        $"Snoozed until {Local(date, zone).ToString("ddd, MMM d", Culture)} at {TimeText(date, zone)}";

    public static string TimeText(DateTimeOffset date, TimeZoneInfo zone) => Local(date, zone).ToString("HH:mm", Culture);

    /// <summary>"to me", "to me, Rui".</summary>
    public static string RecipientSummary(IReadOnlyList<ConversationParticipant> to, IReadOnlyList<ConversationParticipant> cc)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(cc);
        var people = to.Concat(cc).ToList();
        if (people.Count == 0)
        {
            return "to nobody";
        }

        var ordered = people.Where(person => person.IsMe).Concat(people.Where(person => !person.IsMe)).ToList();
        var names = ordered.Select(person => person.IsMe ? "me" : person.FirstName).ToList();
        return "to " + string.Join(", ", names.Take(3)) + (names.Count > 3 ? $" +{names.Count - 3}" : string.Empty);
    }

    /// <summary>"Ana, Rui, Tomás, Clara and you": first names, in order of appearance, "you" last.</summary>
    public static string ParticipantsText(IEnumerable<ConversationParticipant> people)
    {
        ArgumentNullException.ThrowIfNull(people);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var names = new List<string>();
        var includesMe = false;
        foreach (var person in people)
        {
            if (person.IsMe)
            {
                includesMe = true;
                continue;
            }

            if (seen.Add(person.Email.ToLowerInvariant()))
            {
                names.Add(person.FirstName);
            }
        }

        if (includesMe)
        {
            names.Add("you");
        }

        return names.Count switch
        {
            0 => string.Empty,
            1 => names[0],
            _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
        };
    }

    /// <summary>"212 KB", "3.1 MB" (decimal units, one decimal from MB).</summary>
    public static string Size(long bytes)
    {
        if (bytes < 1000)
        {
            return $"{bytes.ToString(Culture)} B";
        }

        if (bytes < 1_000_000)
        {
            return $"{((long)Math.Round(bytes / 1000.0, MidpointRounding.AwayFromZero)).ToString(Culture)} KB";
        }

        return $"{Megabytes(bytes)} MB";
    }

    /// <summary>"4 files, 3.1 MB".</summary>
    public static string AttachmentSummary(IReadOnlyList<ConversationAttachment> attachments)
    {
        ArgumentNullException.ThrowIfNull(attachments);
        var total = attachments.Sum(attachment => attachment.ByteCount);
        return $"{attachments.Count} file{(attachments.Count == 1 ? string.Empty : "s")}, {Size(total)}";
    }

    /// <summary>One decimal like C's <c>%.1f</c> (exact binary ties go to even, which .NET's formatter does not do).</summary>
    private static string Megabytes(long bytes)
    {
        var text = (bytes / 1_000_000.0).ToString("F1", Culture);
        if (bytes % 10_000 == 0 && (bytes / 10_000) % 100 is 25 or 75)
        {
            var tenths = bytes / 100_000;
            tenths += tenths % 2;
            return (tenths / 10).ToString(Culture) + "." + (tenths % 10).ToString(Culture);
        }

        return text;
    }

    private static DateTime Local(DateTimeOffset date, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(date, zone).DateTime;
}
