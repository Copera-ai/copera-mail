using System.Globalization;
using System.Text;

namespace GNative.Core.Preferences;

/// <summary>Hex colours as the custom Thread colour editor takes them.</summary>
public static class HexColor
{
    /// <summary><c>#RRGGBB</c> in upper case from <c>RRGGBB</c>, <c>#RRGGBB</c>, <c>RGB</c> or <c>#RGB</c>; null for anything else.</summary>
    public static string? Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var digits = text.Trim();
        if (digits.StartsWith('#'))
        {
            digits = digits[1..];
        }

        if (!digits.All(char.IsAsciiHexDigit))
        {
            return null;
        }

        if (digits.Length == 3)
        {
            digits = string.Concat(digits.Select(character => new string(character, 2)));
        }

        return digits.Length == 6 ? "#" + digits.ToUpperInvariant() : null;
    }

    public static bool IsValid(string text) => Normalize(text) is not null;

    /// <summary>
    /// The colour of a hue (degrees, 0 to 360) on the picker's strip: fixed saturation and brightness so the strip reads as one family.
    /// </summary>
    public static string FromHue(double degrees, double saturation = 0.62, double brightness = 0.86)
    {
        var hue = (((degrees % 360) + 360) % 360) / 60;
        var chroma = brightness * saturation;
        var x = chroma * (1 - Math.Abs((hue % 2) - 1));
        var (red, green, blue) = (int)hue switch
        {
            0 => (chroma, x, 0.0),
            1 => (x, chroma, 0.0),
            2 => (0.0, chroma, x),
            3 => (0.0, x, chroma),
            4 => (x, 0.0, chroma),
            _ => (chroma, 0.0, x),
        };
        var shift = brightness - chroma;

        static int Byte(double value) => (int)Math.Round(value * 255, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"#{Byte(red + shift):X2}{Byte(green + shift):X2}{Byte(blue + shift):X2}");
    }

    /// <summary>The hue of a hex colour in degrees (0 to 360), for placing the picker's handle.</summary>
    public static double? Hue(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        if (Normalize(hex) is not { } normal)
        {
            return null;
        }

        var value = uint.Parse(normal.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        var red = ((value >> 16) & 0xFF) / 255.0;
        var green = ((value >> 8) & 0xFF) / 255.0;
        var blue = (value & 0xFF) / 255.0;
        var high = Math.Max(red, Math.Max(green, blue));
        var delta = high - Math.Min(red, Math.Min(green, blue));
        if (delta <= 0)
        {
            return 0;
        }

        double sector;
        if (high == red)
        {
            sector = ((green - blue) / delta) % 6;
        }
        else if (high == green)
        {
            sector = ((blue - red) / delta) + 2;
        }
        else
        {
            sector = ((red - green) / delta) + 4;
        }

        var degrees = sector * 60;
        return degrees < 0 ? degrees + 360 : degrees;
    }
}

/// <summary>Sizes as Settings prints them ("0.9 GB", "340 MB"): decimal units, one decimal for GB.</summary>
public static class ByteText
{
    public static string Text(long bytes)
    {
        var value = (double)Math.Max(bytes, 0);
        if (value >= 1_000_000_000)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(value / 1_000_000_000, 1, MidpointRounding.ToEven):F1} GB");
        }

        if (value >= 1_000_000)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(value / 1_000_000, 0, MidpointRounding.ToEven):F0} MB");
        }

        if (value >= 1_000)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(value / 1_000, 0, MidpointRounding.ToEven):F0} KB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{(long)value} B");
    }

    /// <summary>Each part's share of the total, in 0 to 1; all zero gives all zero.</summary>
    public static IReadOnlyList<double> Shares(IReadOnlyList<long> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var total = parts.Sum();
        return total > 0 ? [.. parts.Select(part => (double)part / total)] : [.. parts.Select(_ => 0.0)];
    }
}

/// <summary>A Gmail filter as the editor holds it. The Gmail ids (label, filter) stay outside: <see cref="LabelId"/> is only the picked label.</summary>
public sealed record FilterDraft
{
    public string From { get; init; } = string.Empty;

    public string To { get; init; } = string.Empty;

    public string Subject { get; init; } = string.Empty;

    public string HasWords { get; init; } = string.Empty;

    public string DoesntHave { get; init; } = string.Empty;

    public bool HasAttachment { get; init; }

    public bool SkipInbox { get; init; }

    public bool MarkRead { get; init; }

    public bool Star { get; init; }

    public bool ApplyLabel { get; init; }

    public string? LabelId { get; init; }

    public string? LabelName { get; init; }

    public bool ForwardEnabled { get; init; }

    public string ForwardTo { get; init; } = string.Empty;

    public bool MoveToTrash { get; init; }

    public bool HasCriteria =>
        new[] { From, To, Subject, HasWords, DoesntHave }.Any(text => Clean(text).Length > 0) || HasAttachment;

    public bool HasActions => SkipInbox || MarkRead || Star || MoveToTrash || LabelText is not null || ForwardText is not null;

    /// <summary>Why the filter cannot be saved yet, or null.</summary>
    public string? Problem
    {
        get
        {
            if (!HasCriteria)
            {
                return "Add at least one thing to match.";
            }

            if (ApplyLabel && LabelId is null)
            {
                return "Choose a label to apply.";
            }

            if (!HasActions)
            {
                return "Choose at least one action.";
            }

            if (ForwardEnabled)
            {
                var address = Clean(ForwardTo);
                if (!address.Contains('@', StringComparison.Ordinal) || address.Contains(' ', StringComparison.Ordinal)
                    || address.Split('@', StringSplitOptions.RemoveEmptyEntries).Length != 2)
                {
                    return "Forward to needs an address.";
                }
            }

            return null;
        }
    }

    public bool IsValid => Problem is null;

    /// <summary>The sentence at the top of the editor, from the fields.</summary>
    public string Summary
    {
        get
        {
            var subject = new StringBuilder("Mail");
            if (Clean(From).Length > 0)
            {
                subject.Append(" from ").Append(Clean(From));
            }

            if (Clean(To).Length > 0)
            {
                subject.Append(" to ").Append(Clean(To));
            }

            if (Clean(Subject).Length > 0)
            {
                subject.Append(" with the subject “").Append(Clean(Subject)).Append('”');
            }

            if (Clean(HasWords).Length > 0)
            {
                subject.Append(" with “").Append(Clean(HasWords)).Append('”');
            }

            if (Clean(DoesntHave).Length > 0)
            {
                subject.Append(" without “").Append(Clean(DoesntHave)).Append('”');
            }

            if (HasAttachment)
            {
                subject.Append(" that has an attachment");
            }

            var lead = HasCriteria ? subject.ToString() : "Every message";
            var verbs = new List<string>();
            if (SkipInbox)
            {
                verbs.Add("skips the Inbox");
            }

            if (MarkRead)
            {
                verbs.Add("is marked as read");
            }

            if (Star)
            {
                verbs.Add("gets a star");
            }

            if (LabelText is { } label)
            {
                verbs.Add($"gets {label}");
            }

            if (ForwardText is { } address)
            {
                verbs.Add($"is forwarded to {address}");
            }

            if (MoveToTrash)
            {
                verbs.Add("goes to the Trash");
            }

            return verbs.Count == 0 ? $"{lead} does nothing yet." : $"{lead} {Join(verbs)}.";
        }
    }

    /// <summary>The criteria as a Gmail search, in the list ("from:sentry.io").</summary>
    public string QueryLine
    {
        get
        {
            var parts = new List<string>();
            if (Clean(From).Length > 0)
            {
                parts.Add("from:" + Clean(From));
            }

            if (Clean(To).Length > 0)
            {
                parts.Add("to:" + Clean(To));
            }

            if (Clean(Subject).Length > 0)
            {
                parts.Add("subject:" + Clean(Subject));
            }

            if (Clean(HasWords).Length > 0)
            {
                parts.Add(Clean(HasWords));
            }

            if (Clean(DoesntHave).Length > 0)
            {
                parts.Add("-" + Clean(DoesntHave));
            }

            if (HasAttachment)
            {
                parts.Add("has:attachment");
            }

            return string.Join(' ', parts);
        }
    }

    /// <summary>The actions in one line ("Skip the Inbox, apply Incidents").</summary>
    public string ActionsLine
    {
        get
        {
            var parts = new List<string>();
            if (SkipInbox)
            {
                parts.Add("skip the Inbox");
            }

            if (MarkRead)
            {
                parts.Add("mark as read");
            }

            if (Star)
            {
                parts.Add("star it");
            }

            if (LabelText is { } label)
            {
                parts.Add($"apply {label}");
            }

            if (ForwardText is { } address)
            {
                parts.Add($"forward to {address}");
            }

            if (MoveToTrash)
            {
                parts.Add("move to Trash");
            }

            return parts.Count == 0
                ? "No actions"
                : char.ToUpperInvariant(parts[0][0]) + parts[0][1..] + string.Concat(parts.Skip(1).Select(part => ", " + part));
        }
    }

    private string? LabelText => ApplyLabel && !string.IsNullOrEmpty(LabelName) ? LabelName : null;

    private string? ForwardText
    {
        get
        {
            var address = Clean(ForwardTo);
            return ForwardEnabled && address.Length > 0 ? address : null;
        }
    }

    private static string Clean(string text) => text.Trim();

    private static string Join(List<string> parts) =>
        parts.Count > 1 ? string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1] : parts.FirstOrDefault() ?? string.Empty;
}
