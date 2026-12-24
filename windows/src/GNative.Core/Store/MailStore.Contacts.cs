using System.Text;
using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Store;

public sealed partial class MailStore
{
    internal static int SourceRank(ContactSource source) => source switch
    {
        ContactSource.Contacts => 0,
        ContactSource.Sent => 1,
        ContactSource.OtherContacts => 2,
        _ => 3,
    };

    // MARK: Writing

    /// <summary>Replaces all contacts of one source with <paramref name="contacts"/> (a full list sync) and stores the People API sync token.</summary>
    public Task ReplaceContactsAsync(
        AccountId accountId,
        ContactSource source,
        IReadOnlyList<Contact> contacts,
        string? syncToken,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contacts);
        if (source == ContactSource.Sent)
        {
            throw StoreException.InvalidState("sent is not a People API source");
        }

        return WriteAsync(
            db =>
            {
                RequireAccount(db, accountId);
                db.Execute("DELETE FROM contacts WHERE account_id = ? AND source = ?", accountId.Value, source.Wire());
                foreach (var contact in contacts)
                {
                    db.Execute(
                        """
                        INSERT INTO contacts (account_id, source, resource_name, display_name, given_name, family_name, photo_url)
                        VALUES (?, ?, ?, ?, ?, ?, ?)
                        """,
                        accountId.Value, source.Wire(), contact.ResourceName, contact.DisplayName, contact.GivenName,
                        contact.FamilyName, contact.PhotoUrl);
                    var pk = db.LastInsertRowId;
                    foreach (var email in contact.Emails.Select(address => address.ToLowerInvariant()).Distinct(StringComparer.Ordinal))
                    {
                        db.Execute(
                            "INSERT OR IGNORE INTO contact_emails (contact_pk, account_id, email) VALUES (?, ?, ?)", pk, accountId.Value, email);
                    }
                }

                db.Execute(
                    """
                    INSERT INTO contact_sync (account_id, source, sync_token, synced_at) VALUES (?, ?, ?, ?)
                    ON CONFLICT(account_id, source) DO UPDATE SET sync_token = excluded.sync_token, synced_at = excluded.synced_at
                    """,
                    accountId.Value, source.Wire(), syncToken, Ms(now ?? DateTimeOffset.UtcNow));
            },
            cancellationToken);
    }

    public Task<string?> GetContactSyncTokenAsync(AccountId accountId, ContactSource source, CancellationToken cancellationToken = default) =>
        ReadAsync(
            db => db.Scalar<string>("SELECT sync_token FROM contact_sync WHERE account_id = ? AND source = ?", accountId.Value, source.Wire()),
            cancellationToken);

    /// <summary>Counts people the user wrote to (recipients of sent messages): each call adds one to each address.</summary>
    public Task RecordSentRecipientsAsync(
        AccountId accountId, IReadOnlyList<EmailAddress> recipients, DateTimeOffset? at = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipients);
        return WriteAsync(
            db =>
            {
                RequireAccount(db, accountId);
                foreach (var recipient in recipients)
                {
                    db.Execute(
                        """
                        INSERT INTO sent_recipients (account_id, email, name, count, last_sent) VALUES (?, ?, ?, 1, ?)
                        ON CONFLICT(account_id, email) DO UPDATE SET count = count + 1,
                            name = COALESCE(excluded.name, name), last_sent = MAX(last_sent, excluded.last_sent)
                        """,
                        accountId.Value, recipient.Email, recipient.Name, Ms(at ?? DateTimeOffset.UtcNow));
                }
            },
            cancellationToken);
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
    /// Ranked by how often and how recently the user wrote to the address, then by source (contacts, sent, other contacts,
    /// directory), then by name.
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

    private sealed class Candidate(string email, ContactSource source)
    {
        public string Email { get; } = email;

        public List<string> Names { get; } = [];

        public string? Name { get; private set; }

        public ContactSource Source { get; private set; } = source;

        public long SentCount { get; set; }

        public long LastSent { get; set; }

        public void Consider(ContactSource newSource, string? newName)
        {
            if (!string.IsNullOrEmpty(newName))
            {
                Names.Add(newName);
                if (Name is null || SourceRank(newSource) < SourceRank(Source))
                {
                    Name = newName;
                }
            }

            if (SourceRank(newSource) < SourceRank(Source))
            {
                Source = newSource;
            }
        }

        public bool Matches(IReadOnlyList<string> words)
        {
            var local = Email.Split('@')[0];
            var haystack = Names.Concat([Email, local]).SelectMany(text => Tokens(text.ToLowerInvariant())).ToList();
            var parts = Email.Split('@');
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
                var isWordPart = Rune.IsLetter(rune) || Rune.IsNumber(rune);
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
        var found = new Dictionary<string, Candidate>(StringComparer.Ordinal);
        var contacts = db.Query(
            """
            SELECT e.email, c.source, c.display_name, c.given_name, c.family_name FROM contact_emails e JOIN contacts c ON c.pk = e.contact_pk
            WHERE e.account_id = ?1 AND (e.email LIKE ?2 OR c.display_name LIKE ?2 OR c.given_name LIKE ?2 OR c.family_name LIKE ?2)
            LIMIT 2000
            """,
            accountId.Value, like);
        foreach (var row in contacts)
        {
            var email = row.String("email");
            var source = ContactSourceWire.Parse(row.String("source"));
            if (!found.TryGetValue(email, out var candidate))
            {
                candidate = new Candidate(email, source);
                found[email] = candidate;
            }

            candidate.Consider(source, row.StringOrNull("display_name"));
            candidate.Names.AddRange(new[] { row.StringOrNull("given_name"), row.StringOrNull("family_name") }.OfType<string>());
        }

        var sent = db.Query(
            "SELECT email, name, count, last_sent FROM sent_recipients WHERE account_id = ?1 AND (email LIKE ?2 OR name LIKE ?2) LIMIT 2000",
            accountId.Value, like);
        foreach (var row in sent)
        {
            var email = row.String("email").ToLowerInvariant();
            if (!found.TryGetValue(email, out var candidate))
            {
                candidate = new Candidate(email, ContactSource.Sent);
                found[email] = candidate;
            }

            candidate.SentCount = row.Int64("count");
            candidate.LastSent = row.Int64("last_sent");
            candidate.Consider(ContactSource.Sent, row.StringOrNull("name"));
        }

        var ranked = found.Values
            .Where(candidate => !blocked.Contains(candidate.Email.ToLowerInvariant()) && candidate.Matches(words))
            .ToList();
        ranked.Sort(CompareCandidates);
        return
        [
            .. ranked.Take(limit).Select(candidate => new ContactSuggestion(
                candidate.Name,
                candidate.Email,
                candidate.Source,
                Score(candidate))),
        ];
    }

    private static int CompareCandidates(Candidate left, Candidate right)
    {
        if (left.SentCount != right.SentCount)
        {
            return right.SentCount.CompareTo(left.SentCount);
        }

        if (left.LastSent != right.LastSent)
        {
            return right.LastSent.CompareTo(left.LastSent);
        }

        if (SourceRank(left.Source) != SourceRank(right.Source))
        {
            return SourceRank(left.Source).CompareTo(SourceRank(right.Source));
        }

        var (leftName, rightName) = ((left.Name ?? string.Empty).ToLowerInvariant(), (right.Name ?? string.Empty).ToLowerInvariant());
        return leftName != rightName
            ? string.CompareOrdinal(leftName, rightName)
            : string.CompareOrdinal(left.Email.ToLowerInvariant(), right.Email.ToLowerInvariant());
    }

    /// <summary>
    /// Sent count in the high bits, recency below, source in the lowest. The recency term reproduces the Swift expression
    /// <c>max(lastSent, 0) / 1000 &lt;&lt; 8</c> as Swift evaluates it (a shift binds tighter than a division there, so it
    /// divides by 256 000), so both apps rank the same.
    /// </summary>
    private static long Score(Candidate candidate) =>
        (Math.Min(candidate.SentCount, 1L << 20) << 40)
        | (Math.Max(candidate.LastSent, 0) / (1000L << 8))
        | (long)(3 - SourceRank(candidate.Source));
}
