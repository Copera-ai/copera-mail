using GNative.Core.Mail;

namespace GNative.Desktop.Shell;

/// <summary>
/// What a "show only these accounts" mode lets the app show: nothing set means every account. The Mac gets it from a Focus filter;
/// Windows has no per-app equivalent (Focus assist silences everything), so the state is kept for the same two uses: the window
/// and the notifications follow it. Nothing sets it yet; the Settings part may offer it.
/// </summary>
public sealed record FocusFilterState
{
    public IReadOnlySet<AccountId>? VisibleAccounts { get; init; }

    public bool IsVisible(AccountId id) => VisibleAccounts?.Contains(id) ?? true;

    /// <summary>Notifications follow the same filter.</summary>
    public bool AllowsNotifications(AccountId id) => IsVisible(id);

    public IReadOnlyList<AccountId> Filter(IEnumerable<AccountId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return [.. ids.Where(IsVisible)];
    }
}

/// <summary>
/// "Filter Messages Like These…": the filter the Filters page opens with. The Settings window may already be open on that page, so it
/// also watches <see cref="Revision"/>. <typeparamref name="TDraft"/> is the Settings part's filter draft.
/// </summary>
#pragma warning disable CA1000 // Do not declare static members on generic types: a shared handoff is wanted per draft type.
public sealed class FilterPrefill<TDraft>
    where TDraft : class
{
    private (AccountId Account, TDraft Draft)? _pending;

    public int Revision { get; private set; }

    public static FilterPrefill<TDraft> Shared { get; } = new();

    public void Set(TDraft draft, AccountId account)
    {
        ArgumentNullException.ThrowIfNull(draft);
        _pending = (account, draft);
        Revision++;
    }

    /// <summary>The draft waiting for this account, once.</summary>
    public TDraft? Take(AccountId account)
    {
        if (_pending is not { } pending || pending.Account != account)
        {
            return null;
        }

        _pending = null;
        return pending.Draft;
    }
}
#pragma warning restore CA1000
