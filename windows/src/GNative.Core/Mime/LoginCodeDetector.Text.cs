using System.Globalization;
using System.Text;

namespace GNative.Core.Mime;

public static partial class LoginCodeDetector
{
    private static bool IsAlphanumeric(int scalar)
    {
        var rune = new Rune(scalar);
        return Rune.IsLetter(rune) || Rune.IsNumber(rune);
    }

    private static bool IsAsciiAlnum(int scalar) => scalar is (>= 0x30 and <= 0x39) or (>= 0x41 and <= 0x5A) or (>= 0x61 and <= 0x7A);

    private static bool IsAsciiDigit(int scalar) => scalar is >= 0x30 and <= 0x39;

    private static bool IsAsciiAlpha(int scalar) => scalar is (>= 0x41 and <= 0x5A) or (>= 0x61 and <= 0x7A);

    /// <summary>Lower case without accent, one scalar for one (so the indexes match the original text).</summary>
    private static int Fold(int scalar)
    {
        var lowered = Rune.ToLowerInvariant(new Rune(scalar)).Value;
        return lowered switch
        {
            'á' or 'à' or 'â' or 'ã' or 'ä' or 'å' => 'a',
            'é' or 'è' or 'ê' or 'ë' => 'e',
            'í' or 'ì' or 'î' or 'ï' => 'i',
            'ó' or 'ò' or 'ô' or 'õ' or 'ö' => 'o',
            'ú' or 'ù' or 'û' or 'ü' => 'u',
            'ç' => 'c',
            'ñ' => 'n',
            _ => lowered,
        };
    }

    private static string Str(int[] scalars, int from, int to)
    {
        var sb = new StringBuilder();
        for (var i = from; i < to; i++)
        {
            sb.Append(char.ConvertFromUtf32(scalars[i]));
        }

        return sb.ToString();
    }

    private static int[] ScalarsOf(string text)
    {
        var list = new List<int>(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            list.Add(rune.Value);
        }

        return [.. list];
    }

    private sealed class Haystack
    {
        public Haystack(string subject, string text)
        {
            var all = new List<int>(ScalarsOf(subject));
            SubjectLength = all.Count;
            all.Add('\n');
            all.AddRange(ScalarsOf(text));
            Chars = [.. all];
            Folded = Chars.Select(Fold).ToArray();
            Keywords = FindKeywords();
        }

        public int[] Chars { get; }

        public int[] Folded { get; }

        public int SubjectLength { get; }

        public List<(int Start, int End)> Keywords { get; }

        public bool HasSubjectKeyword => Keywords.Exists(k => k.Start < SubjectLength);

        public bool HasAnyKeyword => Keywords.Count > 0;

        public int Newlines(int from, int to)
        {
            var low = Math.Min(from, to);
            var high = Math.Max(from, to);
            var count = 0;
            for (var i = low; i < high; i++)
            {
                if (Chars[i] == '\n')
                {
                    count++;
                }
            }

            return count;
        }

        private bool StartsWith(int index, string needle)
        {
            var cursor = index;
            foreach (var rune in needle.EnumerateRunes())
            {
                if (cursor >= Folded.Length || Folded[cursor] != rune.Value)
                {
                    return false;
                }

                cursor++;
            }

            return true;
        }

        private bool IsWord(int index) => IsAlphanumeric(Folded[index]);

        private List<(int Start, int End)> FindKeywords()
        {
            var found = new List<(int, int)>();
            var index = 0;
            while (index < Folded.Length)
            {
                if (!IsWord(index) || (index != 0 && IsWord(index - 1)))
                {
                    index++;
                    continue;
                }

                int? hit = null;
                foreach (var stem in StemKeywords)
                {
                    if (StartsWith(index, stem))
                    {
                        hit = Math.Max(hit ?? 0, stem.Length);
                    }
                }

                if (hit is null)
                {
                    foreach (var word in WordKeywords)
                    {
                        if (!StartsWith(index, word))
                        {
                            continue;
                        }

                        var length = word.Length;
                        var afterIndex = index + length;
                        var ends = afterIndex >= Folded.Length || !IsWord(afterIndex);
                        var plural = afterIndex < Folded.Length && Folded[afterIndex] == 's'
                            && (afterIndex + 1 >= Folded.Length || !IsWord(afterIndex + 1));
                        if (ends || plural)
                        {
                            hit = Math.Max(hit ?? 0, length);
                        }
                    }
                }

                if (hit is { } matched)
                {
                    found.Add((index, index + matched));
                    index += matched;
                }
                else
                {
                    index++;
                }
            }

            return found;
        }
    }
}
