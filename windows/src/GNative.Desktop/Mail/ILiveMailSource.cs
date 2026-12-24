using GNative.Core.Mail;
using GNative.Desktop.Services;

namespace GNative.Desktop.Mail;

/// <summary>What the window does to conversations; every call names the accounts through the keys.</summary>
public interface IMailActions
{
    /// <summary>Runs the action through each account's journal (optimistic in the store, queued for Gmail); returns what Undo needs.</summary>
    Task<UndoToken?> PerformAsync(ThreadAction action, IReadOnlyList<ThreadKey> keys);

    /// <summary>Adds or removes a user label on the conversations.</summary>
    Task<UndoToken?> SetLabelAsync(string labelId, bool applied, IReadOnlyList<ThreadKey> keys);

    /// <summary>Moves conversations to a label, out of the Inbox.</summary>
    Task<UndoToken?> MoveAsync(IReadOnlyList<ThreadKey> keys, string labelId);

    /// <summary>Takes an action back (the toast's Undo, Ctrl+Z).</summary>
    Task UndoAsync(UndoToken token);
}

/// <summary>
/// A data source that fills itself in the background (the store behind the accounts). The view model reads it like a fixture and
/// refreshes when <see cref="Changed"/> is raised, always on the UI thread.
/// </summary>
public interface ILiveMailSource : IMailSource, IMailActions
{
    /// <summary>New data arrived (a conversation, a count, the footer). Raised on the UI context.</summary>
    event EventHandler? Changed;

    /// <summary>The first answer for this query has not arrived yet.</summary>
    bool IsLoading(ThreadQuery query);

    /// <summary>The list may have more conversations than it holds (scrolling to the end asks for them).</summary>
    bool HasMore(ThreadQuery query);

    /// <summary>The sidebar footer.</summary>
    SyncStatus Footer { get; }

    /// <summary>Asks for one more page of the list.</summary>
    void LoadMore(ThreadQuery query);

    /// <summary>The user scrolled a list: the background download makes room.</summary>
    void NoteListActivity();

    /// <summary>"Synchronize": a cycle on every account now.</summary>
    void SyncNow();

}
