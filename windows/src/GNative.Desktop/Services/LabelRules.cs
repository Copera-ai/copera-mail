using System.Globalization;
using GNative.Core.Gmail;
using GNative.Core.Preferences;

namespace GNative.Desktop.Services;

/// <summary>Why a label name cannot be used (the sheet shows the text next to the field).</summary>
public enum LabelNameProblem
{
    Empty,
    TooLong,
    Reserved,
    AlreadyExists,
    InvalidCharacters,
}

public sealed class LabelNameException : Exception
{
    public LabelNameException(LabelNameProblem problem)
        : base(LabelNameRules.MessageOf(problem))
    {
        Problem = problem;
    }

    public LabelNameException()
        : this(LabelNameProblem.Empty)
    {
    }

    public LabelNameException(string message)
        : base(message)
    {
    }

    public LabelNameException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public LabelNameProblem Problem { get; }
}

/// <summary>The rules Gmail applies to a label name, checked before the call (LabelNameRules in AppServices+Labels.swift).</summary>
public static class LabelNameRules
{
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "inbox", "sent", "draft", "drafts", "spam", "trash", "starred", "important", "unread", "chats", "all mail", "snoozed", "scheduled",
    };

    public static string MessageOf(LabelNameProblem problem) => problem switch
    {
        LabelNameProblem.Empty => "Enter a name for the label.",
        LabelNameProblem.TooLong => "Label names can have up to 225 characters.",
        LabelNameProblem.Reserved => "That name is used by Gmail. Pick another.",
        LabelNameProblem.AlreadyExists => "A label with this name already exists.",
        _ => "Label names can\u2019t contain control characters or start or end with a slash.",
    };

    /// <summary>The trimmed name, or the reason it is refused. <paramref name="existing"/> are the full names of the account's labels; <paramref name="ignoring"/> is the label being renamed.</summary>
    public static string Validate(string raw, IEnumerable<string> existing, string? ignoring = null)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(existing);
        var name = raw.Trim();
        if (name.Length == 0)
        {
            throw new LabelNameException(LabelNameProblem.Empty);
        }

        if (new StringInfo(name).LengthInTextElements > 225)
        {
            throw new LabelNameException(LabelNameProblem.TooLong);
        }

        if (name.Any(char.IsControl) || name.StartsWith('/') || name.EndsWith('/'))
        {
            throw new LabelNameException(LabelNameProblem.InvalidCharacters);
        }

        if (Reserved.Contains(name.ToLowerInvariant()))
        {
            throw new LabelNameException(LabelNameProblem.Reserved);
        }

        var taken = existing.Any(other =>
            string.Equals(other, name, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(other, ignoring ?? "\0", StringComparison.OrdinalIgnoreCase));
        return taken ? throw new LabelNameException(LabelNameProblem.AlreadyExists) : name;
    }

    /// <summary>"Parent/leaf": a leaf under a parent, or the leaf alone.</summary>
    public static string FullName(string leaf, string? parent) => string.IsNullOrEmpty(parent) ? leaf : parent + "/" + leaf;

    /// <summary>
    /// The renames a label's rename causes: the label itself and every label nested under it ("Old/Child" becomes "New/Child").
    /// <paramref name="labels"/> are (id, full name) of the account's user labels. Throws when a new name is taken by a label that stays.
    /// </summary>
    public static IReadOnlyList<(string Id, string Name)> RenamePlan(IReadOnlyList<(string Id, string Name)> labels, string id, string newLeaf)
    {
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(newLeaf);
        var current = labels.FirstOrDefault(label => label.Id == id);
        if (current.Id is null)
        {
            return [];
        }

        var slash = current.Name.LastIndexOf('/');
        var parent = slash >= 0 ? current.Name[..slash] : null;
        var full = FullName(newLeaf, parent);
        var moving = labels.Where(label => label.Id == id || label.Name.StartsWith(current.Name + "/", StringComparison.Ordinal)).ToList();
        var movingIds = moving.Select(label => label.Id).ToHashSet(StringComparer.Ordinal);
        var renamed = moving.Select(item => (item.Id, Name: item.Id == id ? full : full + item.Name[current.Name.Length..])).ToList();
        foreach (var item in renamed)
        {
            var clash = labels.Any(other => !movingIds.Contains(other.Id) && string.Equals(other.Name, item.Name, StringComparison.OrdinalIgnoreCase));
            if (clash)
            {
                throw new LabelNameException(LabelNameProblem.AlreadyExists);
            }
        }

        return renamed;
    }
}

/// <summary>How a Gmail filter maps to the editor's fields and back (FilterMapping in AppServices+Settings.swift).</summary>
public static class FilterMapping
{
    private const string Inbox = "INBOX";
    private const string Unread = "UNREAD";
    private const string Starred = "STARRED";
    private const string Trash = "TRASH";

    public static FilterDraft Draft(GmailFilter filter, IReadOnlyDictionary<string, string> labels)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(labels);
        var criteria = filter.Criteria;
        var added = filter.Action?.AddLabelIds ?? [];
        var removed = filter.Action?.RemoveLabelIds ?? [];
        var draft = new FilterDraft
        {
            From = criteria?.From ?? string.Empty,
            To = criteria?.To ?? string.Empty,
            Subject = criteria?.Subject ?? string.Empty,
            HasWords = criteria?.Query ?? string.Empty,
            DoesntHave = criteria?.NegatedQuery ?? string.Empty,
            HasAttachment = criteria?.HasAttachment ?? false,
            SkipInbox = removed.Contains(Inbox),
            MarkRead = removed.Contains(Unread),
            Star = added.Contains(Starred),
            MoveToTrash = added.Contains(Trash),
        };
        var custom = added.FirstOrDefault(id => labels.ContainsKey(id));
        if (custom is not null)
        {
            draft = draft with { ApplyLabel = true, LabelId = custom, LabelName = labels[custom] };
        }

        if (filter.Action?.Forward is { Length: > 0 } address)
        {
            draft = draft with { ForwardEnabled = true, ForwardTo = address };
        }

        return draft;
    }

    public static GmailFilter Gmail(FilterDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var criteria = new FilterCriteria
        {
            From = Text(draft.From),
            To = Text(draft.To),
            Subject = Text(draft.Subject),
            Query = Text(draft.HasWords),
            NegatedQuery = Text(draft.DoesntHave),
            HasAttachment = draft.HasAttachment ? true : null,
        };
        var added = new List<string>();
        var removed = new List<string>();
        if (draft.SkipInbox)
        {
            removed.Add(Inbox);
        }

        if (draft.MarkRead)
        {
            removed.Add(Unread);
        }

        if (draft.Star)
        {
            added.Add(Starred);
        }

        if (draft.MoveToTrash)
        {
            added.Add(Trash);
        }

        if (draft.ApplyLabel && draft.LabelId is { } label)
        {
            added.Add(label);
        }

        var action = new FilterAction
        {
            AddLabelIds = added.Count == 0 ? null : added,
            RemoveLabelIds = removed.Count == 0 ? null : removed,
            Forward = draft.ForwardEnabled ? Text(draft.ForwardTo) : null,
        };
        return new GmailFilter { Criteria = criteria, Action = action };
    }

    private static string? Text(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }
}
