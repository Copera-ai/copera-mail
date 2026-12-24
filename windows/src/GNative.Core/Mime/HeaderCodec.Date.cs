using System.Globalization;
using System.Text;

namespace GNative.Core.Mime;

internal static partial class HeaderCodec
{
    /// <summary>RFC 5322 date (with the obsolete zone names) to Unix seconds and the zone offset in minutes.</summary>
    public static MessageDate? ParseDate(string text)
    {
        var cleaned = text;
        var open = cleaned.IndexOf('(', StringComparison.Ordinal);
        if (open >= 0)
        {
            cleaned = cleaned[..open];
        }

        var items = TextUtil.SplitWhere(cleaned.Replace(',', ' '), c => c is ' ' or '\t');
        if (items.Count > 0 && !items[0].Any(char.IsDigit))
        {
            items.RemoveAt(0);
        }

        if (items.Count < 4 || !TryInt(items[0], out var day))
        {
            return null;
        }

        var monthIndex = Array.IndexOf(Months, TextUtil.Prefix(items[1], 3).ToLowerInvariant());
        if (monthIndex < 0 || !TryInt(items[2], out var year))
        {
            return null;
        }

        if (year < 50)
        {
            year += 2000;
        }
        else if (year < 100)
        {
            year += 1900;
        }

        var time = new List<int>();
        foreach (var piece in items[3].Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            if (TryInt(piece, out var n))
            {
                time.Add(n);
            }
        }

        if (time.Count < 2 || day is < 1 or > 31)
        {
            return null;
        }

        var seconds = time.Count > 2 ? time[2] : 0;
        var offset = items.Count > 4 ? ZoneOffset(items[4]) : 0;
        long days = DaysFromCivil(year, monthIndex + 1, day);
        var local = (days * 86_400) + (time[0] * 3_600L) + (time[1] * 60L) + seconds;
        return new MessageDate(local - (offset * 60L), offset);
    }

    private static bool TryInt(string text, out int value) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    private static int ZoneOffset(string zone)
    {
        switch (zone.ToLowerInvariant())
        {
            case "ut" or "utc" or "gmt" or "z": return 0;
            case "est": return -300;
            case "edt": return -240;
            case "cst": return -360;
            case "cdt": return -300;
            case "mst": return -420;
            case "mdt": return -360;
            case "pst": return -480;
            case "pdt": return -420;
        }

        if (zone.Length < 5 || zone[0] is not ('+' or '-'))
        {
            return 0;
        }

        var digits = zone.Substring(1, Math.Min(4, zone.Length - 1));
        if (!int.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
        {
            return 0;
        }

        var minutes = ((value / 100) * 60) + (value % 100);
        return zone[0] == '-' ? -minutes : minutes;
    }

    /// <summary>Days since 1970-01-01 of a proleptic Gregorian date.</summary>
    public static int DaysFromCivil(int year, int month, int day)
    {
        var adjusted = month <= 2 ? year - 1 : year;
        var era = (adjusted >= 0 ? adjusted : adjusted - 399) / 400;
        var yearOfEra = adjusted - (era * 400);
        var shifted = month > 2 ? month - 3 : month + 9;
        var dayOfYear = (((153 * shifted) + 2) / 5) + day - 1;
        var dayOfEra = (yearOfEra * 365) + (yearOfEra / 4) - (yearOfEra / 100) + dayOfYear;
        return (era * 146_097) + dayOfEra - 719_468;
    }

    /// <summary>Inverse of <see cref="DaysFromCivil"/> (64-bit, so hostile timestamps cannot overflow).</summary>
    public static (long Year, int Month, int Day) CivilFromDays(long days)
    {
        var shifted = days + 719_468;
        var era = (shifted >= 0 ? shifted : shifted - 146_096) / 146_097;
        var dayOfEra = shifted - (era * 146_097);
        var yearOfEra = (dayOfEra - (dayOfEra / 1_460) + (dayOfEra / 36_524) - (dayOfEra / 146_096)) / 365;
        var dayOfYear = dayOfEra - ((365 * yearOfEra) + (yearOfEra / 4) - (yearOfEra / 100));
        var monthIndex = ((5 * dayOfYear) + 2) / 153;
        var day = (int)(dayOfYear - (((153 * monthIndex) + 2) / 5) + 1);
        var month = (int)(monthIndex < 10 ? monthIndex + 3 : monthIndex - 9);
        var year = yearOfEra + (era * 400) + (month <= 2 ? 1 : 0);
        return (year, month, day);
    }
}
