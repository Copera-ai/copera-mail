using System.Text.RegularExpressions;

namespace GNative.Desktop.Updates;

public enum ReleaseNoteKind
{
    Paragraph,
    Bullet,
    Heading,
}

/// <summary>A piece of text of a note line. It is always shown literally: nothing in it is ever read as markup.</summary>
public sealed record ReleaseNoteRun(string Text, bool Bold);

public sealed record ReleaseNoteBlock(ReleaseNoteKind Kind, IReadOnlyList<ReleaseNoteRun> Runs);

/// <summary>
/// The simple reading of release notes the update window needs: headings, bullets, **bold** and plain text. Links show their
/// label, and HTML or anything else stays as typed text, because the app puts every run into a text block as plain text.
/// </summary>
public static partial class ReleaseNotes
{
    public static IReadOnlyList<ReleaseNoteBlock> Parse(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return [];
        }

        var blocks = new List<ReleaseNoteBlock>();
        foreach (var raw in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var kind = ReleaseNoteKind.Paragraph;
            if (Heading().Match(line) is { Success: true } heading)
            {
                kind = ReleaseNoteKind.Heading;
                line = heading.Groups[1].Value;
            }
            else if (Bullet().Match(line) is { Success: true } bullet)
            {
                kind = ReleaseNoteKind.Bullet;
                line = bullet.Groups[1].Value;
            }

            var runs = Runs(Link().Replace(line, "$1"), forceBold: kind == ReleaseNoteKind.Heading);
            if (runs.Count > 0)
            {
                blocks.Add(new ReleaseNoteBlock(kind, runs));
            }
        }

        return blocks;
    }

    private static List<ReleaseNoteRun> Runs(string text, bool forceBold)
    {
        var runs = new List<ReleaseNoteRun>();
        var parts = Strong().Split(text);
        // Split on a capture group alternates plain text and the text between the markers; an odd marker count leaves the last
        // part plain, markers included.
        for (var index = 0; index < parts.Length; index++)
        {
            var part = parts[index];
            if (part.Length > 0)
            {
                runs.Add(new ReleaseNoteRun(part, forceBold || index % 2 == 1));
            }
        }

        return runs;
    }

    [GeneratedRegex(@"^#{1,6}\s+(.*\S)\s*$", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(?:[-*+]|\d+[.)])\s+(.*)$", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex Bullet();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex Link();

    // **bold** or __bold__ with something between the markers; the capture keeps the bold text in the odd positions.
    [GeneratedRegex(@"(?:\*\*|__)(?=\S)(.+?)(?<=\S)(?:\*\*|__)", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex Strong();
}
