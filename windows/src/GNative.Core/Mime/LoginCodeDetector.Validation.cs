using System.Globalization;
using System.Text;

namespace GNative.Core.Mime;

public static partial class LoginCodeDetector
{
    private static bool AllIn(int[] chars, int from, int to, Func<int, bool> predicate)
    {
        for (var i = from; i < to; i++)
        {
            if (!predicate(chars[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static int CountIn(int[] chars, int from, int to, Func<int, bool> predicate)
    {
        var count = 0;
        for (var i = from; i < to; i++)
        {
            if (predicate(chars[i]))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>Length (4 to 8) and make-up: numbers, or letters with at least one digit.</summary>
    private static bool AcceptValue(string value)
    {
        var compact = ScalarsOf(value).Where(IsAsciiAlnum).ToList();
        return compact.Count is >= 4 and <= 8 && compact.Exists(IsAsciiDigit);
    }

    private static readonly HashSet<int> BadBefore = ScalarsOf("$€£¥#/\\_+@=&?").ToHashSet();
    private static readonly HashSet<int> BadAfter = ScalarsOf("%/\\_@+=").ToHashSet();
    private static readonly HashSet<int> Glue = ScalarsOf(":,.-").ToHashSet();

    /// <summary>Characters glued to the candidate: dates, times, amounts, URLs, e-mails, versions.</summary>
    private static bool NeighboursOk(int[] chars, int start, int end)
    {
        int? previous = start >= 1 ? chars[start - 1] : null;
        int? next = end < chars.Length ? chars[end] : null;
        int? beforePrevious = start >= 2 ? chars[start - 2] : null;
        int? afterNext = end + 1 < chars.Length ? chars[end + 1] : null;
        if (previous is { } p && BadBefore.Contains(p))
        {
            return false;
        }

        if (previous is { } p2 && beforePrevious is { } bp && Glue.Contains(p2) && IsAsciiAlnum(bp))
        {
            return false;
        }

        if (next is { } n && BadAfter.Contains(n))
        {
            return false;
        }

        if (next is { } n2 && afterNext is { } an && Glue.Contains(n2) && IsAsciiAlnum(an))
        {
            return false;
        }

        return true;
    }

    private static bool RejectedByWords(Haystack haystack, int start, int end, string value)
    {
        var before = WordsBefore(haystack.Folded, start, 3);
        if (before.Exists(NotACodeBefore.Contains))
        {
            return true;
        }

        if (before.Count > 0 && CurrencyBefore.Contains(before[0]))
        {
            return true;
        }

        var after = WordAfter(haystack.Folded, end);
        if (after is not null && NotACodeAfter.Contains(after))
        {
            return true;
        }

        if (YearLike(value))
        {
            var nearMonth = (before.Count > 0 && Months.Contains(before[0]))
                || (before.Count > 1 && (before[1] == "de" || before[1] == "of") && before.Count > 2 && Months.Contains(before[2]))
                || (after is not null && Months.Contains(after));
            var copyright = false;
            if (start > 0)
            {
                for (var i = Math.Max(start - 2, 0); i < start; i++)
                {
                    copyright |= haystack.Chars[i] == '©';
                }
            }

            if (nearMonth || copyright)
            {
                return true;
            }
        }

        return false;
    }

    // MARK: - Links

    private static bool SubjectIsCodeMail(string subject)
    {
        var folded = Str(ScalarsOf(subject).Select(Fold).ToArray(), 0, ScalarsOf(subject).Length);
        return SubjectCodePhrases.Any(p => folded.Contains(p, StringComparison.Ordinal));
    }

    /// <summary>True when a keyword or label (code, OTP, PIN) sits right before the candidate: "code: 5A3F9C", "verification code is 123456".</summary>
    private static bool IsLabeled(Haystack haystack, int start)
    {
        var words = WordsBefore(haystack.Folded, start, 2);
        if (words.Count > 0)
        {
            if (LabelWords.Contains(words[0]))
            {
                return true;
            }

            if (Copulas.Contains(words[0]) && words.Count > 1 && LabelWords.Contains(words[1]))
            {
                return true;
            }
        }

        return haystack.Keywords.Exists(keyword =>
            keyword.End <= start && start - keyword.End <= 4
            && AllIn(haystack.Chars, keyword.End, start, c => c is ' ' or ':' or '-'));
    }

    /// <summary>A keyword within a few words of the candidate on the same line.</summary>
    private static bool HasStrongContext(Haystack haystack, int start, int end) =>
        haystack.Keywords.Exists(keyword =>
        {
            var gap = keyword.End <= start ? start - keyword.End : keyword.Start - end;
            if (!(keyword.End <= start || keyword.Start >= end) || gap > 40)
            {
                return false;
            }

            return haystack.Newlines(Math.Min(keyword.End, start), Math.Max(keyword.End, start)) == 0
                && haystack.Newlines(Math.Min(keyword.Start, end), Math.Max(keyword.Start, end)) == 0;
        });

    /// <summary>Commit ids, run numbers and other identifiers look like codes. They count only when an OTP label comes right before.</summary>
    private static bool LooksLikeACode(Haystack haystack, int start, int end, string value)
    {
        var compact = ScalarsOf(value).Where(IsAsciiAlnum).ToList();
        var hasLetter = compact.Exists(IsAsciiAlpha);
        if (IsLabeled(haystack, start))
        {
            return true;
        }

        // Letters among the digits: only with a real OTP phrase close by.
        if (hasLetter && !HasStrongContext(haystack, start, end))
        {
            return false;
        }

        // 7 to 8 hex characters with a letter and a digit: a short git commit id.
        if (hasLetter && compact.Count >= 7 && compact.TrueForAll(s => IsAsciiDigit(s) || s is (>= 'a' and <= 'f') or (>= 'A' and <= 'F')))
        {
            return false;
        }

        if (WordsBefore(haystack.Folded, start, 2).Exists(IdentifierBefore.Contains))
        {
            return false;
        }

        // A token in parentheses or brackets closing the subject: "Fix the thing (536b922)".
        if (start < haystack.SubjectLength && start >= 1 && (haystack.Chars[start - 1] == '(' || haystack.Chars[start - 1] == '[')
            && end < haystack.Chars.Length && (haystack.Chars[end] == ')' || haystack.Chars[end] == ']'))
        {
            return false;
        }

        return true;
    }
}
