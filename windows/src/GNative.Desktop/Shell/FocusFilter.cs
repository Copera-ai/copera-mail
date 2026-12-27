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
