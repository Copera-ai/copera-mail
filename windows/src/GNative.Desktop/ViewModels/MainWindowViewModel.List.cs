using GNative.Core.Mail;
using GNative.Desktop.Design;
using GNative.Desktop.Mail;
using GNative.Desktop.Navigation;
using GNative.Desktop.Shell;
using GNative.Desktop.Updates;
using GNative.Desktop.Views;

namespace GNative.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void BuildList(bool incremental)
    {
        var scope = Navigation.Scope;
        ListTitle = Navigation.Mailbox switch
        {
            MailboxSelection.SystemBox { Mailbox: SystemMailbox.Inbox } when scope.IsAll => "Unified Inbox",
            MailboxSelection.SystemBox { Mailbox: SystemMailbox.Inbox } when scope.IsView => ViewName(scope),
            MailboxSelection.SystemBox box => box.Mailbox.Title(),
            MailboxSelection.LabelBox label => LabelName(label.Account, label.LabelId),
            _ => string.Empty,
        };
        var unread = _rows.Count(row => row.IsUnread);
        ListSubtitle = unread > 0 ? $"{unread} unread" : string.Empty;
        SearchPlaceholder = scope.Account is { } id
            ? $"Search {_accountList.FirstOrDefault(a => a.Id == id)?.Name ?? "mail"}"
            : scope.IsView ? $"Search {ViewName(scope)}" : "Search all mail";
        FooterText = FooterFor(_rows.Count);
        UpdateListState();
        UpdateSyncFooter();

        var fresh = BuildEntries(incremental);
        // The view binds to the list instance: it is told only when the instance or its whole content changed. Edits (insert, remove) reach
        // it through the collection's own events, and re-assigning the same list would make the view treat it as a new source.
        var replaced = true;
        if (incremental && _entries.Count > 0)
        {
            EntriesUpdating?.Invoke(this, EventArgs.Empty);
            replaced = ApplyDifference(fresh);
        }
        else
        {
            _entries = new EntryList(fresh);
            _selectedEntry = null;
            _selectedPosition = -1;
        }

        if (replaced)
        {
            Raise(nameof(Entries));
        }

        Raise(nameof(Filter));
        Raise(nameof(SortText));
    }

    private List<ThreadListEntry> BuildEntries(bool reuse)
    {
        Dictionary<ThreadKey, ThreadListEntry>? known = null;
        Dictionary<string, ThreadListEntry>? knownTitles = null;
        if (reuse)
        {
            known = new Dictionary<ThreadKey, ThreadListEntry>(_entries.Count);
            knownTitles = [];
            foreach (var entry in _entries)
            {
                if (entry.Key is { } key)
                {
                    known[key] = entry;
                }
                else
                {
                    knownTitles[entry.Title] = entry;
                }
            }
        }

        var entries = new List<ThreadListEntry>(_rows.Count + 4);
        foreach (var section in ThreadGrouper.Sections(_rows, _source.Now, _zone, _sort == ListSort.Newest))
        {
            entries.Add(knownTitles is not null && knownTitles.TryGetValue(section.Title, out var header) ? header : ThreadListEntry.Header(section.Title));
            foreach (var row in section.Rows)
            {
                if (known is not null && known.TryGetValue(row.Key, out var old))
                {
                    if (!ReferenceEquals(old.Row, row) && old.Row != row)
                    {
                        // SW-89: new data for a conversation already in the list (marking it read, a star, a new snippet) updates the
                        // entry and its view model in place. Replacing the entry would make the list drop the open conversation's selection.
                        old.Update(row, TimeOf);
                    }

                    entries.Add(old);
                }
                else
                {
                    entries.Add(ThreadListEntry.ForRow(row, _makeRow));
                }
            }
        }

        return entries;
    }

    /// <summary>
    /// Edits the list into <paramref name="fresh"/> with the fewest insertions and removals (entries are compared by instance:
    /// unchanged rows were reused). A change that touches too many rows is a reset instead.
    /// </summary>
    private bool ApplyDifference(List<ThreadListEntry> fresh)
    {
        const int MaxEdits = 400;
        var current = _entries.ToArray();
        var oldSet = new HashSet<ThreadListEntry>(current, ReferenceEqualityComparer.Instance);
        var newSet = new HashSet<ThreadListEntry>(fresh, ReferenceEqualityComparer.Instance);
        var placed = new HashSet<ThreadListEntry>(ReferenceEqualityComparer.Instance);
        var edits = new List<(bool Insert, int Index, ThreadListEntry Entry)>();
        int i = 0, j = 0;
        while (j < fresh.Count && edits.Count <= MaxEdits)
        {
            var wanted = fresh[j];
            if (i < current.Length)
            {
                var existing = current[i];
                if (ReferenceEquals(existing, wanted))
                {
                    i++;
                    j++;
                    continue;
                }

                if (!newSet.Contains(existing) || placed.Contains(existing))
                {
                    edits.Add((false, j, existing));
                    i++;
                    continue;
                }
            }

            if (oldSet.Contains(wanted))
            {
                placed.Add(wanted);
            }

            edits.Add((true, j, wanted));
            j++;
        }

        for (var tail = current.Length - i; j >= fresh.Count && tail > 0 && edits.Count <= MaxEdits; tail--)
        {
            edits.Add((false, fresh.Count, current[i++]));
        }

        if (edits.Count > MaxEdits)
        {
            _entries.ReplaceAll(fresh);
            return true;
        }

        foreach (var (insert, index, entry) in edits)
        {
            if (insert)
            {
                _entries.Insert(index, entry);
            }
            else
            {
                _entries.RemoveAt(index);
            }
        }

        return false;
    }

    private ThreadRowViewModel RowOf(ThreadRow row)
    {
        var (text, icon) = TimeOf(row);
        return new ThreadRowViewModel(row, TintKeys.For(_tintOf(row.Key.Account)), text, icon, row.Key == Navigation.SelectedThread, _checked.Contains(row.Key));
    }

    /// <summary>Snoozed rows show when they return (the default 08:00 is left out), scheduled rows when they go out.</summary>
    private (string Text, TimeIcon Icon) TimeOf(ThreadRow row)
    {
        if (row.SnoozedUntil is { } until)
        {
            var text = ThreadDateFormatter.FutureText(until, _source.Now, _zone).Replace(" 08:00", string.Empty, StringComparison.Ordinal);
            return (text, TimeIcon.Snoozed);
        }

        return row.ScheduledAt is { } at
            ? (ThreadDateFormatter.FutureText(at, _source.Now, _zone), TimeIcon.Scheduled)
            : (ThreadDateFormatter.Text(row.Date, _source.Now, _zone), TimeIcon.None);
    }

    private void BuildReader()
    {
        SyncSelectedEntry();
        SelectedThread = _selectedEntry?.Thread;
        // The open row may have been updated in place (same view model): the reader header follows its data.
        Raise(nameof(ReaderSubject));
        Raise(nameof(ReaderSender));
        Raise(nameof(ReaderMeta));
        Raise(nameof(HasNoSelection));
        var total = _rows.Count;
        var position = _selectedEntry is not null ? _selectedPosition : -1;
        var index = -1;
        if (position >= 0)
        {
            var titles = 0;
            for (var at = 0; at < position; at++)
            {
                if (_entries[at].IsHeader)
                {
                    titles++;
                }
            }

            index = position - titles;
        }

        PositionText = total == 0 ? string.Empty : index >= 0 ? $"{index + 1} of {total}" : $"{total} threads";
    }
}
