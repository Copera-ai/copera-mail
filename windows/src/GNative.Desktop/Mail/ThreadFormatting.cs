using System.Globalization;

namespace GNative.Desktop.Mail;

/// <summary>A group of rows under a 28 px title (Today, Yesterday, ...).</summary>
public sealed record ThreadSection(string Title, IReadOnlyList<ThreadRow> Rows);

/// <summary>Groups rows (ported from ThreadGrouper in ThreadListFormatting.swift). The week starts on Monday.</summary>
public static class ThreadGrouper
{
    private static readonly string[] Titles = ["Today", "Yesterday", "Earlier this week", "Earlier"];

    public static IReadOnlyList<ThreadSection> Sections(IEnumerable<ThreadRow> rows, DateTimeOffset now, TimeZoneInfo zone, bool newestFirst = true)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var buckets = new Dictionary<string, List<ThreadRow>>();
        foreach (var row in rows)
        {
            var title = Title(row.Date, now, zone);
            if (!buckets.TryGetValue(title, out var bucket))
            {
                bucket = [];
                buckets[title] = bucket;
            }

            bucket.Add(row);
        }

        // Fixed chronological order, whatever the first row is (a pinned old row must not lead).
        var order = newestFirst ? Titles : Titles.Reverse();
        return [.. order.Where(buckets.ContainsKey).Select(title => new ThreadSection(title, buckets[title]))];
    }

    public static string Title(DateTimeOffset date, DateTimeOffset now, TimeZoneInfo zone)
    {
        var day = LocalDate(date, zone);
        var today = LocalDate(now, zone);
        if (day == today)
        {
            return "Today";
        }

        if (day == today.AddDays(-1))
        {
            return "Yesterday";
        }

        var weekStart = WeekStart(today);
        return day >= weekStart && day < weekStart.AddDays(7) ? "Earlier this week" : "Earlier";
    }

    internal static DateTime LocalDate(DateTimeOffset value, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(value, zone).Date;

    /// <summary>Monday of the week of <paramref name="day"/>.</summary>
    internal static DateTime WeekStart(DateTime day) =>
        day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
}

/// <summary>Short date text of a list row (ported from ThreadDateFormatter): time today, weekday this week, otherwise "Dec 17".</summary>
public static class ThreadDateFormatter
{
    public static string Text(DateTimeOffset date, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(date, zone);
        var title = ThreadGrouper.Title(date, now, zone);
        if (title == "Today")
        {
            return Format(local, "HH:mm");
        }

        // Yesterday of the same week is a weekday name too; only a different week falls to the date.
        var weekStart = ThreadGrouper.WeekStart(ThreadGrouper.LocalDate(now, zone));
        var day = local.Date;
        return day >= weekStart && day < weekStart.AddDays(7) ? Format(local, "ddd") : Format(local, "MMM d");
    }

    /// <summary>"Tomorrow 08:00" style text for snoozed and scheduled rows.</summary>
    public static string FutureText(DateTimeOffset date, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(date, zone);
        var time = Format(local, "HH:mm");
        var today = ThreadGrouper.LocalDate(now, zone);
        if (local.Date == today)
        {
            return "Today " + time;
        }

        return local.Date == today.AddDays(1) ? "Tomorrow " + time : Format(local, "MMM d") + " " + time;
    }

    private static string Format(DateTimeOffset value, string format) =>
        value.ToString(format, CultureInfo.InvariantCulture);
}

public static class Counts
{
    /// <summary>
    /// Exact counter text of the sidebar rows: nothing at zero, the whole number with the culture's grouping ("1,284") up to 9,999, then
    /// compact with one decimal ("12.5k") so it still fits the row. Shared with the Mac (<c>shared/vectors/sidebar-count.json</c>).
    /// </summary>
    public static string? Sidebar(int count, CultureInfo? culture = null)
    {
        if (count <= 0)
        {
            return null;
        }

        if (count <= 9_999)
        {
            return Grouped(count, culture);
        }

        var tenths = (count + 50) / 100;
        var whole = tenths / 10;
        var text = whole.ToString(CultureInfo.InvariantCulture);
        return tenths % 10 == 0 ? text + "k" : text + "." + (tenths % 10).ToString(CultureInfo.InvariantCulture) + "k";
    }

    /// <summary>A count with the culture's digit grouping ("12,480"); zero and negatives print as "0".</summary>
    public static string Grouped(int count, CultureInfo? culture = null) =>
        Math.Max(count, 0).ToString("N0", culture ?? CultureInfo.CurrentCulture);

    /// <summary>Counter pill text shared by the rail and the sidebar: 1 to 99, then "99+"; nothing at zero.</summary>
    public static string? Capped(int count, int cap = 99) =>
        count <= 0 ? null : count > cap ? string.Create(CultureInfo.InvariantCulture, $"{cap}+") : count.ToString(CultureInfo.InvariantCulture);
}
