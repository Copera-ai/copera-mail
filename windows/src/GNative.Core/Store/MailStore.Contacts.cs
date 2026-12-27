using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Store;

/// <summary>Contacts are addresses harvested from message headers: email, name, last time seen and how many times.</summary>
public sealed partial class MailStore
{
    // MARK: Writing

    /// <summary>Counts each address once more (people who wrote to the account, or were written to). The newest non-empty name wins.</summary>
    public Task HarvestContactsAsync(
        AccountId accountId, IReadOnlyList<EmailAddress> addresses, DateTimeOffset? seenAt = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, accountId);
                var tally = new Dictionary<string, (EmailAddress Address, int Count)>(StringComparer.Ordinal);
                foreach (var address in addresses.Where(address => address.Email.Length > 0))
                {
                    TallyContact(tally, address);
                }

                AddContacts(db, accountId, tally, Ms(seenAt ?? DateTimeOffset.UtcNow));
            },
            cancellationToken);
    }

    /// <summary>Counts people the user wrote to (recipients of sent messages): each call adds one to each address.</summary>
    public Task RecordSentRecipientsAsync(
        AccountId accountId, IReadOnlyList<EmailAddress> recipients, DateTimeOffset? at = null, CancellationToken cancellationToken = default) =>
        HarvestContactsAsync(accountId, recipients, at, cancellationToken);

    internal static void TallyContact(Dictionary<string, (EmailAddress Address, int Count)> tally, EmailAddress address)
    {
        var key = address.Email.ToLowerInvariant();
        tally.TryGetValue(key, out var previous);
        var keep = address.Name is null && previous.Address is not null ? previous.Address : address;
        tally[key] = (keep, previous.Count + 1);
    }

    internal static void AddContacts(Db db, AccountId accountId, Dictionary<string, (EmailAddress Address, int Count)> tally, long seenAt)
    {
        foreach (var (email, entry) in tally)
        {
            var name = string.IsNullOrEmpty(entry.Address.Name) ? null : entry.Address.Name;
            db.Execute(
                """
                INSERT INTO contacts (account_id, email, name, last_seen, count) VALUES (?, ?, ?, ?, ?)
                ON CONFLICT(account_id, email) DO UPDATE SET count = count + excluded.count,
                    name = COALESCE(excluded.name, name), last_seen = MAX(last_seen, excluded.last_seen)
                """,
                accountId.Value, email, name, seenAt, entry.Count);
        }
    }

    public Task BlockAsync(string email, AccountId accountId, CancellationToken cancellationToken = default) =>
        WriteAsync(
            db =>
            {
                RequireAccount(db, accountId);
                db.Execute("INSERT OR IGNORE INTO contact_blocklist (account_id, email) VALUES (?, ?)", accountId.Value, email);
            },
            cancellationToken);

    public Task UnblockAsync(string email, AccountId accountId, CancellationToken cancellationToken = default) =>
        WriteAsync(db => db.Execute("DELETE FROM contact_blocklist WHERE account_id = ? AND email = ?", accountId.Value, email), cancellationToken);

    // MARK: Suggestions

    /// <summary>
    /// Autocomplete: every word typed must be the beginning of a word of the name or of the address (or the address as a whole).
    /// Ranked by how often and how recently the address was seen, then by name.
    /// </summary>
    public Task<IReadOnlyList<ContactSuggestion>> GetSuggestionsAsync(
        AccountId accountId, string prefix, int limit = 8, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        var words = prefix.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || limit <= 0)
        {
            return Task.FromResult<IReadOnlyList<ContactSuggestion>>([]);
        }

        return ReadAsync(db => RankSuggestions(db, accountId, words, limit), cancellationToken);
    }

    private sealed record Candidate(string Email, string? Name, long Count, long LastSeen)
    {
        public bool Matches(IReadOnlyList<string> words)
        {
            var parts = Email.Split('@');
            var local = parts[0];
            var haystack = new[] { Name ?? string.Empty, Email, local }.SelectMany(text => Tokens(text.ToLowerInvariant())).ToList();
            var domain = parts.Length > 1 ? parts[1].ToLowerInvariant() : string.Empty;
            var lowered = Email.ToLowerInvariant();
            return words.All(word =>
                lowered.StartsWith(word, StringComparison.Ordinal)
                || domain.StartsWith(word, StringComparison.Ordinal)
                || haystack.Any(token => token.StartsWith(word, StringComparison.Ordinal)));
        }

        /// <summary>The runs of letters and digits of <paramref name="text"/> (everything else separates).</summary>
        private static IEnumerable<string> Tokens(string text)
        {
            var start = -1;
            var index = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                var isWordPart = System.Text.Rune.IsLetter(rune) || System.Text.Rune.IsNumber(rune);
                if (isWordPart && start < 0)
                {
                    start = index;
                }
                else if (!isWordPart && start >= 0)
                {
                    yield return text[start..index];
                    start = -1;
                }

                index += rune.Utf16SequenceLength;
            }

            if (start >= 0)
            {
                yield return text[start..];
            }
        }
    }

    private static IReadOnlyList<ContactSuggestion> RankSuggestions(Db db, AccountId accountId, string[] words, int limit)
    {
        var blocked = db.Strings("SELECT email FROM contact_blocklist WHERE account_id = ?", accountId.Value)
            .Select(email => email.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var like = "%" + words[0].Replace("%", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal) + "%";
        var rows = db.Query(
            "SELECT email, name, count, last_seen FROM contacts WHERE account_id = ?1 AND (email LIKE ?2 OR name LIKE ?2) LIMIT 2000",
            accountId.Value, like);
        var ranked = rows
            .Select(row => new Candidate(row.String("email"), row.StringOrNull("name"), row.Int64("count"), row.Int64("last_seen")))
            .Where(candidate => !blocked.Contains(candidate.Email.ToLowerInvariant()) && candidate.Matches(words))
            .ToList();
        ranked.Sort(CompareCandidates);
        return
        [
            .. ranked.Take(limit).Select(candidate => new ContactSuggestion(
                candidate.Name,
                candidate.Email.ToLowerInvariant(),
                (Math.Min(candidate.Count, 1L << 20) << 40) | (Math.Max(candidate.LastSeen, 0) / (1000L << 8)))),
        ];
    }

    private static int CompareCandidates(Candidate left, Candidate right)
    {
        if (left.Count != right.Count)
        {
            return right.Count.CompareTo(left.Count);
        }

        if (left.LastSeen != right.LastSeen)
        {
            return right.LastSeen.CompareTo(left.LastSeen);
        }

        var (leftName, rightName) = ((left.Name ?? string.Empty).ToLowerInvariant(), (right.Name ?? string.Empty).ToLowerInvariant());
        return leftName != rightName
            ? string.CompareOrdinal(leftName, rightName)
            : string.CompareOrdinal(left.Email.ToLowerInvariant(), right.Email.ToLowerInvariant());
    }
}
