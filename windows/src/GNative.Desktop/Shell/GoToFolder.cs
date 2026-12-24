using System.Globalization;
using GNative.Core.Mail;
using GNative.Desktop.Mail;

namespace GNative.Desktop.Shell;

public enum FolderGlyph
{
    Inbox,
    Starred,
    Snoozed,
    Sent,
    Drafts,
    AllMail,
    Spam,
    Trash,
    Label,
}

/// <summary>One folder the panel can open: a system mailbox of every account, or a label of one account.</summary>
public sealed record FolderChoice(
    string Id, string Title, FolderGlyph Glyph, RailAccount? Account, string? TintKey, AccountScope Scope, MailboxSelection Mailbox)
{
    /// <summary>Every system mailbox (in the scope on screen) and every label of every account.</summary>
    public static IReadOnlyList<FolderChoice> All(
        IReadOnlyList<RailAccount> accounts,
        Func<AccountId, IReadOnlyList<SidebarLabel>> labelsOf,
        Func<AccountId, string> tintKeyOf,
        AccountScope currentScope)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(labelsOf);
        ArgumentNullException.ThrowIfNull(tintKeyOf);
        var choices = new List<FolderChoice>();
        foreach (var mailbox in SystemMailboxInfo.All)
        {
            choices.Add(new FolderChoice(
                "system-" + mailbox, mailbox.Title(), GlyphOf(mailbox), null, null, currentScope, MailboxSelection.System(mailbox)));
        }

        foreach (var account in accounts)
        {
            foreach (var label in labelsOf(account.Id))
            {
                choices.Add(new FolderChoice(
                    "label-" + account.Id.Value + "-" + label.Id, label.Name, FolderGlyph.Label, account, tintKeyOf(account.Id),
                    AccountScope.ForAccount(account.Id), MailboxSelection.Label(account.Id, label.Id)));
            }
        }

        return choices;
    }

    /// <summary>The folders whose title contains the query (case-insensitive); all of them for an empty query.</summary>
    public static IReadOnlyList<FolderChoice> Matching(string query, IReadOnlyList<FolderChoice> choices)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(choices);
        var text = query.Trim();
        return text.Length == 0
            ? choices
            : [.. choices.Where(choice => CultureInfo.CurrentCulture.CompareInfo.IndexOf(choice.Title, text, CompareOptions.IgnoreCase) >= 0)];
    }

    private static FolderGlyph GlyphOf(SystemMailbox mailbox) => mailbox switch
    {
        SystemMailbox.Inbox => FolderGlyph.Inbox,
        SystemMailbox.Starred => FolderGlyph.Starred,
        SystemMailbox.Snoozed => FolderGlyph.Snoozed,
        SystemMailbox.Sent => FolderGlyph.Sent,
        SystemMailbox.Drafts => FolderGlyph.Drafts,
        SystemMailbox.AllMail => FolderGlyph.AllMail,
        SystemMailbox.Spam => FolderGlyph.Spam,
        SystemMailbox.Trash => FolderGlyph.Trash,
        _ => throw new ArgumentOutOfRangeException(nameof(mailbox)),
    };
}

/// <summary>
/// Ctrl+Shift+O: a panel to type a folder name and jump to it, across accounts (GoToFolderPanel.swift). The query filters, the arrow keys
/// move the highlight, Enter picks it, Escape leaves.
/// </summary>
public sealed class GoToFolderModel
{
    private readonly IReadOnlyList<FolderChoice> _choices;
    private string _query = string.Empty;

    public GoToFolderModel(IReadOnlyList<FolderChoice> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        _choices = choices;
        Results = choices;
    }

    public IReadOnlyList<FolderChoice> Results { get; private set; }

    public int Highlighted { get; private set; }

    public string Query
    {
        get => _query;
        set
        {
            _query = value ?? string.Empty;
            Results = FolderChoice.Matching(_query, _choices);
            Highlighted = 0;
        }
    }

    public FolderChoice? HighlightedChoice => Highlighted >= 0 && Highlighted < Results.Count ? Results[Highlighted] : null;

    public void MoveDown() => Highlighted = Math.Min(Highlighted + 1, Math.Max(Results.Count - 1, 0));

    public void MoveUp() => Highlighted = Math.Max(Highlighted - 1, 0);
}
