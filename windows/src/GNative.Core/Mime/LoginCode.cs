using System.Globalization;
using System.Text;

namespace GNative.Core.Mime;

/// <summary>What was found: a code to type (no spaces or hyphens), or a link that signs in directly (magic link).</summary>
public sealed record LoginCodeKind
{
    private LoginCodeKind()
    {
    }

    /// <summary>The code, when this is a code.</summary>
    public string? Code { get; private init; }

    /// <summary>The link, when this is a magic link.</summary>
    public Uri? Link { get; private init; }

    public static LoginCodeKind OfCode(string code) => new() { Code = code };

    public static LoginCodeKind OfLink(Uri link) => new() { Link = link };
}

/// <summary>How much the detector trusts the finding.</summary>
public enum LoginConfidence
{
    /// <summary>Only the subject talks about login and the code is alone on its line.</summary>
    Low = 0,

    /// <summary>A keyword is in the same stretch, but far.</summary>
    Medium = 1,

    /// <summary>The keyword sits next to the code (same line or neighbouring line).</summary>
    High = 2,
}

/// <summary>A login code or magic link found in a message.</summary>
/// <param name="Kind">The code or the link.</param>
/// <param name="Confidence">How much the detector trusts it.</param>
public sealed record LoginCode(LoginCodeKind Kind, LoginConfidence Confidence)
{
    public string? Code => Kind.Code;

    public Uri? Link => Kind.Link;
}

/// <summary>
/// Detector of login codes (4 to 8 characters next to a login keyword in English, Portuguese, Spanish, German or French) and of
/// magic links. Dates, amounts, phones, postal codes, years, card endings and order numbers do not count. A pure function: nothing leaves
/// the machine.
/// </summary>
public static class LoginCodeDetector
{
    private const int NearBefore = 80;
    private const int NearAfter = 50;
    private const int NearWide = 200;

    private static readonly string[] WordKeywords =
    [
        "otp", "passcode", "pin", "login", "signin", "logon", "token",
        "2fa", "mfa", "senha", "password", "passwort", "kennwort", "connexion", "verificacao",
        "verificacion", "verification", "confirmacao", "confirmacion",
    ];

    private static readonly string[] StemKeywords =
    [
        "verif", "authent", "autentic", "anmeld", "einmal", "bestatigung", "sicherheitscode", "one-time",
        "onetime", "one time", "sign in", "sign-in", "log in", "log-in", "two-factor", "two factor",
        "security code", "iniciar sesion", "inicio de sesion", "iniciar sessao", "usage unique", "uso unico",
        "mot de passe", "magic link", "magic-link",

        // The bare word "code" is not a keyword ("code check", "source code", "promo code"): only OTP phrases are.
        "access code", "auth code", "confirmation code", "confirm code", "secure code", "your code is", "your code:",
        "enter this code", "enter the code", "enter your code", "codigo de acesso", "codigo de acceso",
        "codigo de seguranca", "codigo de seguridad", "codigo de entrada", "login code", "otp code",
    ];

    /// <summary>Phrases that make a subject clearly a code mail even when the sender is a notification bot.</summary>
    private static readonly string[] SubjectCodePhrases =
    [
        "verification code", "security code", "sign-in code", "sign in code", "login code", "log in code", "one-time",
        "one time", "otp", "confirmation code", "two-factor", "2fa", "your code is", "access code", "auth code",
        "codigo de verificacao", "codigo de acesso", "codigo de seguranca", "codigo de verificacion",
        "verifizierungscode", "anmeldecode", "code de verification",
    ];

    private static readonly string[] BotDomains =
    [
        "github.com", "gitlab", "circleci", "travis-ci", "bitbucket", "buildkite", "jenkins", "dev.azure.com",
        "azure-devops", "visualstudio.com", "appveyor", "drone.io", "codecov", "readthedocs",
    ];

    private static readonly HashSet<string> BotLocalParts = new(StringComparer.Ordinal)
    {
        "notifications", "notification", "ci", "builds", "build", "actions", "pipeline", "pipelines", "jenkins",
        "noreply-ci", "gitlab", "alerts",
    };

    /// <summary>Words right before a token that say it is an identifier (commit, run, PR), not a code.</summary>
    private static readonly HashSet<string> IdentifierBefore = new(StringComparer.Ordinal)
    {
        "commit", "commits", "sha", "hash", "run", "runs", "pr", "pull", "attempt", "build", "merge", "revision", "rev",
        "branch", "tag", "release",
    };

    private static readonly HashSet<string> LabelWords = new(StringComparer.Ordinal)
    {
        "code", "codes", "codigo", "kode", "otp", "pin", "passcode", "password", "token", "senha", "passwort",
    };

    private static readonly HashSet<string> Copulas = new(StringComparer.Ordinal) { "is", "es", "ist", "e", "est", "lautet", "eh" };

    private static readonly HashSet<string> NotACodeBefore = new(StringComparer.Ordinal)
    {
        "order", "orders", "pedido", "pedidos", "invoice", "fatura", "nota", "tracking", "rastreio",
        "ticket", "case", "protocolo", "protocol", "reference", "referencia", "ref", "booking", "reserva",
        "bestellung", "bestellnummer", "commande", "facture", "numero", "account", "conta", "cuenta",
        "konto", "zip", "zipcode", "postal", "cep", "phone", "telefone", "tel", "celular", "fone",
        "whatsapp", "cpf", "cnpj", "ssn", "iban", "card", "cartao", "tarjeta", "karte", "carte", "ending",
        "final", "terminado", "terminando", "last", "promo", "coupon", "cupom", "cupon", "discount",
        "desconto", "voucher", "gift", "referral", "item", "sku", "product", "produto",
    };

    private static readonly HashSet<string> NotACodeAfter = new(StringComparer.Ordinal)
    {
        "usd", "brl", "eur", "gbp", "reais", "real", "dollars", "dolares", "euros", "pts", "points",
        "pontos", "km", "kg", "mg", "ml", "min", "minutes", "minutos", "minuten", "hours", "horas", "days",
        "dias", "seconds", "segundos", "am", "pm", "h", "hrs", "items", "itens", "users", "usuarios",
        "views",
    };

    private static readonly HashSet<string> CurrencyBefore = new(StringComparer.Ordinal) { "usd", "brl", "eur", "gbp", "r$", "us$", "$" };

    private static readonly HashSet<string> Months = new(StringComparer.Ordinal)
    {
        "jan", "january", "janeiro", "enero", "januar", "janvier", "feb", "february", "fevereiro", "febrero",
        "februar", "fevrier", "mar", "march", "marco", "marzo", "marz", "mars", "apr", "april", "abril",
        "avril", "may", "maio", "mayo", "mai", "jun", "june", "junho", "junio", "juni", "juin", "jul",
        "july", "julho", "julio", "juli", "juillet", "aug", "august", "agosto", "aout", "sep", "sept",
        "september", "setembro", "septiembre", "septembre", "oct", "october", "outubro", "octubre",
        "oktober", "octobre", "nov", "november", "novembro", "noviembre", "novembre", "dec", "december",
        "dezembro", "diciembre", "dezember", "decembre",
    };

    private static readonly string[] LinkHints =
        ["magic", "signin", "sign-in", "sign_in", "login", "log-in", "log_in", "verify", "auth", "token"];

    private static readonly string[] StrongLinkHints = ["magic", "signin", "sign-in", "sign_in", "login", "log-in", "log_in"];

    private static readonly string[] LinkExcluded =
        ["unsubscribe", "optout", "opt-out", "opt_out", "preferences", "privacy", "terms", "pixel", "forgot", "reset-password", "resetpassword"];

    /// <summary>
    /// Looks for a code or magic link. <paramref name="htmlLinks"/> are the <c>href</c>s of the HTML in document order (the main button
    /// usually comes first). A code beats a link unless the link is more trusted.
    /// </summary>
    public static LoginCode? Detect(string subject, string text, IReadOnlyList<Uri>? htmlLinks = null, string? sender = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(text);
        if (sender is not null && IsNotificationBot(sender) && !SubjectIsCodeMail(subject))
        {
            return null;
        }

        var haystack = new Haystack(subject, text);
        var code = Candidates(haystack)
            .OrderByDescending(c => c.Confidence)
            .ThenBy(c => c.Start)
            .Cast<Candidate?>()
            .FirstOrDefault();

        (Uri Url, LoginConfidence Level)? link = null;
        foreach (var url in (htmlLinks ?? []).Concat(TextUrls(text)))
        {
            if (LinkConfidence(url, haystack) is { } level && (link is null || level > link.Value.Level))
            {
                link = (url, level);
            }
        }

        if (code is { } c && link is { } l)
        {
            return l.Level > c.Confidence
                ? new LoginCode(LoginCodeKind.OfLink(l.Url), l.Level)
                : new LoginCode(LoginCodeKind.OfCode(c.Value), c.Confidence);
        }

        if (code is { } onlyCode)
        {
            return new LoginCode(LoginCodeKind.OfCode(onlyCode.Value), onlyCode.Confidence);
        }

        return link is { } onlyLink ? new LoginCode(LoginCodeKind.OfLink(onlyLink.Url), onlyLink.Level) : null;
    }

    // MARK: - Text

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

    private static List<(int Start, int End)> Runs(int[] chars)
    {
        var output = new List<(int, int)>();
        var index = 0;
        while (index < chars.Length)
        {
            if (IsAsciiAlnum(chars[index]))
            {
                var start = index;
                while (index < chars.Length && IsAsciiAlnum(chars[index]))
                {
                    index++;
                }

                output.Add((start, index));
            }
            else
            {
                index++;
            }
        }

        return output;
    }

    private static bool IsSeparator(int scalar) => scalar is '-' or '.' or '/' or ':' or ',';

    /// <summary>The words right before <paramref name="position"/>, nearest first, up to <paramref name="count"/>.</summary>
    private static List<string> WordsBefore(int[] folded, int position, int count)
    {
        var words = new List<string>();
        var index = position;
        while (words.Count < count && index > 0)
        {
            while (index > 0 && !IsAlphanumeric(folded[index - 1]) && folded[index - 1] != '$')
            {
                index--;
            }

            var end = index;
            while (index > 0 && (IsAlphanumeric(folded[index - 1]) || folded[index - 1] == '$'))
            {
                index--;
            }

            if (index == end)
            {
                break;
            }

            words.Add(Str(folded, index, end));
        }

        return words;
    }

    private static string? WordAfter(int[] folded, int position)
    {
        var index = position;
        while (index < folded.Length && !IsAlphanumeric(folded[index]) && folded[index] != '%')
        {
            if (folded[index] == '\n')
            {
                return null;
            }

            index++;
        }

        var start = index;
        if (index < folded.Length && folded[index] == '%')
        {
            return "%";
        }

        while (index < folded.Length && IsAlphanumeric(folded[index]))
        {
            index++;
        }

        return index > start ? Str(folded, start, index) : null;
    }

    private readonly record struct Candidate(string Value, int Start, LoginConfidence Confidence);

    private static bool YearLike(string value) =>
        value.Length == 4 && value.All(c => c is >= '0' and <= '9')
        && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year is >= 1900 and <= 2099;

    private static LoginConfidence? Confidence(Haystack haystack, int start, int end, bool standalone)
    {
        var inSubject = start < haystack.SubjectLength;
        LoginConfidence? best = null;
        foreach (var keyword in haystack.Keywords)
        {
            LoginConfidence? level = null;
            if (keyword.End <= start)
            {
                var gap = start - keyword.End;
                if (gap <= NearBefore && haystack.Newlines(keyword.End, start) <= 4)
                {
                    level = LoginConfidence.High;
                }
                else if (gap <= NearWide)
                {
                    level = LoginConfidence.Medium;
                }
            }
            else if (keyword.Start >= end)
            {
                var gap = keyword.Start - end;
                if (gap <= NearAfter && haystack.Newlines(end, keyword.Start) <= 1)
                {
                    level = LoginConfidence.High;
                }
                else if (gap <= NearWide)
                {
                    level = LoginConfidence.Medium;
                }
            }

            // A code in the subject only counts with a keyword in the subject itself; the body, with its own.
            if (level is { } current && inSubject != (keyword.Start < haystack.SubjectLength))
            {
                level = (LoginConfidence)Math.Min((int)current, (int)LoginConfidence.Medium);
            }

            if (level is { } found && (best is null || found > best))
            {
                best = found;
            }
        }

        if (best is null && standalone && haystack.HasSubjectKeyword && !inSubject)
        {
            best = LoginConfidence.Low;
        }

        return best;
    }

    private static List<Candidate> Candidates(Haystack haystack)
    {
        var chars = haystack.Chars;
        var all = Runs(chars);
        var output = new List<Candidate>();
        var index = 0;
        while (index < all.Count)
        {
            var run = all[index];
            var start = run.Start;
            var end = run.End;
            var consumed = 1;
            var value = Str(chars, start, end);

            if (index + 1 < all.Count)
            {
                var next = all[index + 1];
                var gap = next.Start - run.End;
                var separatorOk = gap == 1 && (chars[run.End] == ' ' || chars[run.End] == '-');
                var firstLength = run.End - run.Start;
                var secondLength = next.End - next.Start;
                if (separatorOk && (firstLength == 3 || firstLength == 4) && firstLength == secondLength
                    && !(AllIn(chars, run.Start, run.End, IsAsciiAlpha) || AllIn(chars, next.Start, next.End, IsAsciiAlpha)))
                {
                    var thirdGlued = next.End + 1 < chars.Length && IsSeparator(chars[next.End]) && IsAsciiAlnum(chars[next.End + 1]);
                    var beforeGlued = start >= 2 && IsSeparator(chars[start - 1]) && IsAsciiAlnum(chars[start - 2]);
                    if (!thirdGlued && !beforeGlued)
                    {
                        value = Str(chars, start, run.End) + Str(chars, next.Start, next.End);
                        end = next.End;
                        consumed = 2;
                    }
                }
            }

            index += consumed;

            if (!AcceptValue(value) || !NeighboursOk(chars, start, end) || RejectedByWords(haystack, start, end, value))
            {
                continue;
            }

            var lineStart = Array.LastIndexOf(chars, '\n', Math.Max(start - 1, 0)) is var back && start > 0 && back >= 0 ? back + 1 : 0;
            var lineEndSearch = Array.IndexOf(chars, '\n', end);
            var lineEnd = lineEndSearch < 0 ? chars.Length : lineEndSearch;
            var standalone = CountIn(chars, lineStart, lineEnd, IsAsciiAlnum) == ScalarsOf(value).Count(IsAsciiAlnum);
            if (Confidence(haystack, start, end, standalone) is not { } level)
            {
                continue;
            }

            if (!LooksLikeACode(haystack, start, end, value))
            {
                continue;
            }

            // Years only count when the keyword is right next to them.
            if (YearLike(value) && level != LoginConfidence.High)
            {
                continue;
            }

            var compact = value.Replace("-", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal);
            output.Add(new Candidate(compact, start, level));
        }

        return output;
    }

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

    private static List<Uri> TextUrls(string text)
    {
        var output = new List<Uri>();
        var position = 0;
        while (true)
        {
            var found = text.IndexOf("http", position, StringComparison.Ordinal);
            if (found < 0)
            {
                break;
            }

            var tail = text[found..];
            if (tail.StartsWith("http://", StringComparison.Ordinal) || tail.StartsWith("https://", StringComparison.Ordinal))
            {
                var end = tail.Length;
                for (var i = 0; i < tail.Length; i++)
                {
                    if (char.IsWhiteSpace(tail[i]) || "<>\"')]".Contains(tail[i], StringComparison.Ordinal))
                    {
                        end = i;
                        break;
                    }
                }

                var candidate = tail[..end].TrimEnd('.', ',', ';', '!');
                if (Uri.TryCreate(candidate, UriKind.Absolute, out var url) && url.Host.Length > 0)
                {
                    output.Add(url);
                }

                position = found + Math.Max(end, 4);
            }
            else
            {
                position = found + 4;
            }
        }

        return output;
    }

    private static bool LongToken(string segment)
    {
        var scalars = ScalarsOf(segment);
        if (!scalars.All(s => IsAsciiAlnum(s) || s is '-' or '_' or '.' or '~' or '%' or '='))
        {
            return false;
        }

        var length = scalars.Length;
        var hasDigit = scalars.Any(IsAsciiDigit);
        var hasLetter = scalars.Any(IsAsciiAlpha);
        return length >= 32 || (length >= 20 && hasDigit && hasLetter);
    }

    private static bool HasLongToken(Uri uri)
    {
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(LongToken))
        {
            return true;
        }

        var query = uri.Query.TrimStart('?');
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                continue;
            }

            string value;
            try
            {
                value = Uri.UnescapeDataString(pair[(equals + 1)..]);
            }
            catch (UriFormatException)
            {
                continue;
            }

            if (LongToken(value))
            {
                return true;
            }

            var scalars = ScalarsOf(value);
            if (scalars.Length >= 16 && scalars.Any(IsAsciiDigit) && scalars.All(s => IsAsciiAlnum(s) || s is '-' or '_' or '.'))
            {
                return true;
            }
        }

        return false;
    }

    private static LoginConfidence? LinkConfidence(Uri url, Haystack haystack)
    {
        if (!url.IsAbsoluteUri || !(url.Scheme is "http" or "https"))
        {
            return null;
        }

        var lower = (url.AbsolutePath + url.Query).ToLowerInvariant();
        var whole = url.Host.ToLowerInvariant() + lower;
        if (LinkExcluded.Any(e => whole.Contains(e, StringComparison.Ordinal)))
        {
            return null;
        }

        var strong = StrongLinkHints.Any(h => lower.Contains(h, StringComparison.Ordinal));
        var hinted = strong || LinkHints.Any(h => lower.Contains(h, StringComparison.Ordinal));
        if (!hinted || !HasLongToken(url) || !haystack.HasAnyKeyword)
        {
            return null;
        }

        return strong && haystack.HasSubjectKeyword ? LoginConfidence.High : LoginConfidence.Medium;
    }

    // MARK: - Sender

    /// <summary>"Name &lt;a@b.c&gt;" or "a@b.c" to ("a", "b.c") in lower case.</summary>
    private static (string Local, string Domain)? AddressParts(string sender)
    {
        var address = sender;
        var open = sender.LastIndexOf('<');
        var close = sender.LastIndexOf('>');
        if (open >= 0 && close >= 0 && open < close)
        {
            address = sender[(open + 1)..close];
        }

        var pieces = TextUtil.TrimHorizontal(address.ToLowerInvariant()).Split('@');
        return pieces.Length == 2 ? (pieces[0], pieces[1]) : null;
    }

    /// <summary>CI and repository notification senders (GitHub Actions, GitLab pipelines, ...): their mail carries commit ids, not codes.</summary>
    internal static bool IsNotificationBot(string sender)
    {
        if (AddressParts(sender) is not { } parts)
        {
            return false;
        }

        if (!BotDomains.Any(d => parts.Domain.Contains(d, StringComparison.Ordinal)))
        {
            return false;
        }

        return parts.Domain != "github.com" || BotLocalParts.Contains(parts.Local);
    }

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
