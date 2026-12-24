using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Search;

/// <summary>"Narrow it down": up to three operators that would cut the current results, picked from what they contain.</summary>
internal static class NarrowIt
{
    public const int MaxSuggestions = 3;

    /// <summary><paramref name="labelNames"/> maps (account, label id) to the user label name; system labels are left out.</summary>
    public static IReadOnlyList<NarrowSuggestion> Suggestions(
        Query query, IReadOnlyList<MailThread> results, IReadOnlyDictionary<AccountId, Dictionary<string, string>> labelNames)
    {
        if (results.Count <= 1)
        {
            return [];
        }

        var present = OperatorsPresent(query.Expression);
        var output = new List<NarrowSuggestion>();
        if (!present.Contains("from") && TopSender(results) is { } sender)
        {
            output.Add(sender);
        }

        if (!present.Contains("has"))
        {
            var withAttachments = results.Count(thread => thread.HasAttachments);
            if (withAttachments > 0 && withAttachments < results.Count)
            {
                output.Add(new NarrowSuggestion(NarrowKind.Attachment, "has:attachment", "Has attachment", withAttachments));
            }
        }

        if (!present.Contains("label") && TopLabel(results, labelNames) is { } label)
        {
            output.Add(label);
        }

        if (!present.Contains("is"))
        {
            var unread = results.Count(thread => thread.IsUnread);
            if (unread > 0 && unread < results.Count)
            {
                output.Add(new NarrowSuggestion(NarrowKind.Unread, "is:unread", "Unread", unread));
            }
        }

        return [.. output.Take(MaxSuggestions)];
    }

    /// <summary>The highest count, ties to the smallest key (the Swift <c>max(by:)</c> over <c>(value, key)</c>).</summary>
    private static KeyValuePair<string, int>? Best(Dictionary<string, int> counts)
    {
        KeyValuePair<string, int>? best = null;
        foreach (var pair in counts)
        {
            if (best is null || pair.Value > best.Value.Value
                || (pair.Value == best.Value.Value && string.CompareOrdinal(pair.Key, best.Value.Key) < 0))
            {
                best = pair;
            }
        }

        return best;
    }

    private static NarrowSuggestion? TopSender(IReadOnlyList<MailThread> results)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var thread in results)
        {
            foreach (var email in thread.Participants.Select(person => person.Email.ToLowerInvariant()).Distinct(StringComparer.Ordinal))
            {
                counts[email] = counts.GetValueOrDefault(email) + 1;
            }

            foreach (var person in thread.Participants)
            {
                // Assigning a missing name clears the entry, as assigning nil to a Swift dictionary does.
                if (person.Name is { } name)
                {
                    names[person.Email.ToLowerInvariant()] = name;
                }
                else
                {
                    names.Remove(person.Email.ToLowerInvariant());
                }
            }
        }

        if (Best(counts) is not { } best || best.Value < 2)
        {
            return null;
        }

        return new NarrowSuggestion(
            NarrowKind.Sender,
            QueryTerm.Address(AddressField.From, best.Key).GmailString,
            names.GetValueOrDefault(best.Key) ?? best.Key,
            best.Value);
    }

    private static NarrowSuggestion? TopLabel(
        IReadOnlyList<MailThread> results, IReadOnlyDictionary<AccountId, Dictionary<string, string>> names)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var thread in results)
        {
            var userLabels = names.TryGetValue(thread.AccountId, out var map)
                ? thread.LabelIds.Select(id => map.GetValueOrDefault(id)).OfType<string>()
                : [];
            foreach (var name in userLabels.Distinct(StringComparer.Ordinal))
            {
                counts[name] = counts.GetValueOrDefault(name) + 1;
            }
        }

        if (Best(counts) is not { } best || best.Value < 1 || best.Value >= results.Count)
        {
            return null;
        }

        var value = LocalTranslator.Normalize(best.Key);
        return new NarrowSuggestion(NarrowKind.Label, QueryTerm.Label(value).GmailString, best.Key, best.Value);
    }

    private static HashSet<string> OperatorsPresent(QueryExpr expression)
    {
        switch (expression)
        {
            case QueryExpr.AndExpr conjunction:
                return Union(conjunction.Items);
            case QueryExpr.OrExpr disjunction:
                return Union(disjunction.Items);
            case QueryExpr.NotExpr negation:
                return OperatorsPresent(negation.Inner);
            case QueryExpr.TermExpr term:
                return term.Term switch
                {
                    QueryTerm.AddressTerm { Field: AddressField.From } => ["from"],
                    QueryTerm.HasTerm => ["has"],
                    QueryTerm.LabelTerm => ["label"],
                    QueryTerm.FlagTerm => ["is"],
                    _ => [],
                };
            default:
                return [];
        }
    }

    private static HashSet<string> Union(IEnumerable<QueryExpr> items)
    {
        var all = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            all.UnionWith(OperatorsPresent(item));
        }

        return all;
    }
}
