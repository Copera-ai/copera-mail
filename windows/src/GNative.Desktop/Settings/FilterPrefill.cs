using GNative.Core.Mail;
using GNative.Core.Preferences;

namespace GNative.Desktop.Settings;

/// <summary>A filter the app proposes (from a message's menu: "Create a filter from this sender"); the Filters page picks it up when it opens.</summary>
public sealed class FilterPrefill
{
    private (AccountId Account, FilterDraft Draft)? _pending;

    public static FilterPrefill Shared { get; } = new();

    /// <summary>Changes each time a filter is proposed; the open Filters page reloads when it sees a new one.</summary>
    public int Revision { get; private set; }

    public event EventHandler? Proposed;

    public void Propose(AccountId account, FilterDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        _pending = (account, draft);
        Revision++;
        Proposed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The proposed filter for this account, once.</summary>
    public FilterDraft? Take(AccountId account)
    {
        if (_pending is { } pending && pending.Account == account)
        {
            _pending = null;
            return pending.Draft;
        }

        return null;
    }
}
