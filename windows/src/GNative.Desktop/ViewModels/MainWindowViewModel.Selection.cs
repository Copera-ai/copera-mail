using GNative.Core.Mail;
using GNative.Desktop.Services;

namespace GNative.Desktop.ViewModels;

/// <summary>
/// Several conversations at once (ThreadListView.swift, `selected: Set<ThreadKey>`). The set is made of stable ids
/// (account id plus mailbox plus thread id, see <see cref="ThreadKey"/>), never of list positions. With one conversation chosen it is
/// simply the open conversation; with two or more the reader shows the bulk panel and the actions act on the whole set.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private readonly HashSet<ThreadKey> _checked = [];
    private ThreadKey? _anchor;
    private bool _selectMode;
    private (ThreadKey From, ThreadKey To)? _advance;

    /// <summary>The conversations chosen with Ctrl+click, Shift+click or Ctrl+A. Empty or two and more, never exactly one.</summary>
    public IReadOnlyCollection<ThreadKey> CheckedKeys => _checked;

    public int CheckedCount => _checked.Count;

    /// <summary>Two or more conversations are chosen: the reader area shows the bulk panel.</summary>
    public bool HasBulkSelection => _checked.Count >= 2;

    /// <summary>The reader pane's title while several conversations are chosen (the Mac's "N Conversations Selected").</summary>
    public string BulkTitle => $"{_checked.Count} Conversations Selected";

    public const string BulkMessage = "Choose what to do with all of them.";

    public const string BulkHint = "Press Esc to clear the selection";

    /// <summary>The list header's bulk bar title ("3 selected").</summary>
    public string BulkCountText => $"{_checked.Count} selected";

    /// <summary>
    /// The Select button of the list header is on: every row shows a check circle and a click toggles the row instead of opening it.
    /// With it on, a single chosen row stays chosen (it does not open), so the first click of a selection works too.
    /// </summary>
    public bool IsSelectMode => _selectMode;

    /// <summary>The select-all box of the bulk bar: on when every loaded row is chosen, <c>null</c> (indeterminate) when only some are.</summary>
    public bool? SelectAllState => _checked.Count == 0 ? false : _checked.Count >= _rows.Count ? true : null;

    /// <summary>"Mark as read" is offered: at least one chosen conversation is unread.</summary>
    public bool ShowsMarkRead => HasBulkSelection && _rows.Any(row => row.IsUnread && _checked.Contains(row.Key));

    /// <summary>"Mark as unread" is offered: at least one chosen conversation is read. Both show when the set is mixed.</summary>
    public bool ShowsMarkUnread => HasBulkSelection && _rows.Any(row => !row.IsUnread && _checked.Contains(row.Key));

    public void ToggleSelectMode() => SetSelectMode(!_selectMode);

    /// <summary>Turns select mode on (nothing is open then) or off (the chosen set is forgotten).</summary>
    public void SetSelectMode(bool on)
    {
        if (_selectMode == on)
        {
            return;
        }

        _selectMode = on;
        if (on)
        {
            if (Navigation.SelectedThread is not null)
            {
                Navigation.ClearSelection();
            }
        }
        else
        {
            ClearChecked();
        }

        Raise(nameof(IsSelectMode));
        RaiseChecked();
    }

    /// <summary>Esc on the list: leaves select mode, else forgets the chosen set.</summary>
    public void Escape()
    {
        if (_selectMode)
        {
            SetSelectMode(false);
        }
        else
        {
            ClearChecked();
        }
    }

    /// <summary>The select-all box: every loaded row, or nothing when every row is already chosen.</summary>
    public void ToggleSelectAll()
    {
        if (SelectAllState == true)
        {
            ClearChecked();
        }
        else
        {
            CheckAllLoaded();
        }
    }

    public bool IsChecked(ThreadKey key) => _checked.Contains(key);

    /// <summary>Ctrl+click: adds the conversation to the set, or takes it out. The open conversation joins the set first.</summary>
    public void ToggleChecked(ThreadKey key)
    {
        if (PositionOf(key) < 0)
        {
            return;
        }

        var next = new HashSet<ThreadKey>(_checked);
        if (next.Count == 0 && !_selectMode && Navigation.SelectedThread is { } open)
        {
            _ = next.Add(open);
        }

        if (!next.Remove(key))
        {
            _ = next.Add(key);
        }

        _anchor = key;
        Commit(next);
    }

    /// <summary>
    /// Shift+click: every conversation between the anchor (the last one clicked, or the open one) and this one, in the order the list
    /// shows them (day titles are skipped).
    /// </summary>
    public void ExtendCheckedTo(ThreadKey key)
    {
        var to = PositionOf(key);
        if (to < 0)
        {
            return;
        }

        var from = _anchor is { } anchor ? PositionOf(anchor) : -1;
        if (from < 0 && Navigation.SelectedThread is { } open)
        {
            from = PositionOf(open);
            _anchor = open;
        }

        if (from < 0)
        {
            from = to;
            _anchor = key;
        }

        var next = new HashSet<ThreadKey>();
        for (var at = Math.Min(from, to); at <= Math.Max(from, to); at++)
        {
            if (_entries[at].Key is { } inside)
            {
                _ = next.Add(inside);
            }
        }

        Commit(next);
    }

    /// <summary>Ctrl+A: every conversation of the list as it is loaded.</summary>
    public void CheckAllLoaded()
    {
        var next = new HashSet<ThreadKey>();
        foreach (var entry in _entries)
        {
            if (entry.Key is { } key)
            {
                _ = next.Add(key);
            }
        }

        _anchor ??= Navigation.SelectedThread;
        Commit(next);
    }

    /// <summary>Esc: forgets the set (nothing is open afterwards).</summary>
    public void ClearChecked()
    {
        if (_checked.Count > 0)
        {
            Commit([]);
        }
    }

    /// <summary>The set becomes <paramref name="next"/>; fewer than two means the plain single selection.</summary>
    private void Commit(HashSet<ThreadKey> next)
    {
        ThreadKey? single = null;
        if (next.Count == 1 && !_selectMode)
        {
            single = next.First();
            next = [];
        }

        var changed = _checked.Where(key => !next.Contains(key)).Concat(next.Where(key => !_checked.Contains(key))).ToList();
        var wasBulk = HasBulkSelection;
        _checked.Clear();
        _checked.UnionWith(next);
        foreach (var key in changed)
        {
            MarkEntry(key);
        }

        if (HasBulkSelection && Navigation.SelectedThread is not null)
        {
            // The reader gives way to the bulk panel; the remembered route forgets the open conversation too.
            Navigation.ClearSelection();
        }

        if (single is { } only)
        {
            Navigation.SelectThread(only);
        }

        if (wasBulk != HasBulkSelection || HasBulkSelection || changed.Count > 0)
        {
            RaiseChecked();
        }
    }

    private void RaiseChecked()
    {
        Raise(nameof(CheckedCount));
        Raise(nameof(HasBulkSelection));
        Raise(nameof(BulkTitle));
        Raise(nameof(BulkCountText));
        Raise(nameof(SelectAllState));
        Raise(nameof(ShowsMarkRead));
        Raise(nameof(ShowsMarkUnread));
    }

    /// <summary>Shows or hides the mark of one row, when its view model already exists (a row made later reads the set itself).</summary>
    private void MarkEntry(ThreadKey key)
    {
        var position = PositionOf(key);
        if (position >= 0 && _entries[position] is { HasViewModel: true } entry)
        {
            entry.Thread!.IsChecked = _checked.Contains(key);
        }
    }

    /// <summary>Drops a conversation that left the list (archived, trashed, moved) from the set.</summary>
    private void PruneChecked()
    {
        if (_checked.Count == 0)
        {
            return;
        }

        var present = new HashSet<ThreadKey>(_rows.Select(row => row.Key));
        var gone = _checked.Where(key => !present.Contains(key)).ToList();
        if (gone.Count == 0)
        {
            return;
        }

        _ = _checked.RemoveWhere(key => !present.Contains(key));
        if (_checked.Count < 2 && !_selectMode)
        {
            // What is left is not a selection any more: its marks go out (the rows may still be in the old list).
            var left = _checked.ToList();
            _checked.Clear();
            foreach (var key in left)
            {
                MarkEntry(key);
            }
        }

        RaiseChecked();
    }

    // Actions

    /// <summary>
    /// Before an archive, trash or spam of the open conversation: the one that opens in its place (the next in the list, else the
    /// previous), so the reader keeps going instead of going blank.
    /// </summary>
    private void PrepareAdvance(ThreadAction action, IReadOnlyList<ThreadKey> keys)
    {
        _advance = null;
        if (action.Kind is not (ThreadActionKind.Archive or ThreadActionKind.Trash or ThreadActionKind.ReportSpam)
            || Navigation.SelectedThread is not { } open
            || !keys.Contains(open))
        {
            return;
        }

        var position = PositionOf(open);
        if (position < 0)
        {
            return;
        }

        var leaving = new HashSet<ThreadKey>(keys);
        for (var step = 1; step >= -1; step -= 2)
        {
            for (var at = position + step; at >= 0 && at < _entries.Count; at += step)
            {
                if (_entries[at].Key is { } candidate && !leaving.Contains(candidate))
                {
                    _advance = (open, candidate);
                    return;
                }
            }
        }
    }
}
