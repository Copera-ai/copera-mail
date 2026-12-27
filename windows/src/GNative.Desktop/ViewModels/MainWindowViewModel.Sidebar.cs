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
    private void BuildRail()
    {
        var scope = Navigation.Scope;
        var byId = _accountList.ToDictionary(account => account.Id);
        // A refresh that only changes counts updates the circles in place (their controls are not rebuilt); the set or order of accounts,
        // views, colours or members changing replaces the list.
        var accounts = _accountList.Select((account, index) => (Account: account, Tint: _tintOf(account.Id), Index: index + 1)).ToList();
        if (Accounts.Count == accounts.Count && Accounts.Select((item, index) => item.IsSameItem(accounts[index].Account, accounts[index].Tint, accounts[index].Index)).All(same => same))
        {
            for (var index = 0; index < accounts.Count; index++)
            {
                Accounts[index].Update(accounts[index].Account);
                Accounts[index].IsActive = scope.Account == accounts[index].Account.Id;
            }
        }
        else
        {
            Accounts = [.. accounts.Select(entry => new AccountItemViewModel(entry.Account, entry.Tint, entry.Index) { IsActive = scope.Account == entry.Account.Id })];
        }

        var views = _viewStore.Views.Select(view =>
        {
            var members = view.AccountIds.Where(byId.ContainsKey).ToList();
            return new ViewItemViewModel(
                view,
                [.. members.Select(id => byId[id].Name)],
                [.. members.Select(id => TintKeys.For(_tintOf(id)))],
                AccountViewRules.Unread(view, _accountList.Select(account => (account.Id, account.Unread))))
            {
                IsActive = scope.View == view.Id,
            };
        }).ToList();
        if (Views.Count == views.Count && Views.Select((item, index) => item.IsSameItem(views[index])).All(same => same))
        {
            for (var index = 0; index < views.Count; index++)
            {
                Views[index].UpdateUnread(views[index]);
                Views[index].IsActive = views[index].IsActive;
            }
        }
        else
        {
            Views = views;
        }

        Raise(nameof(HasViews));
        Raise(nameof(CanAddView));
        Raise(nameof(AddViewDisabledReason));
        var all = ShowsAllAccounts
            ? new AllAccountsItemViewModel(
                [.. _accountList.Take(3).Select(account => TintKeys.For(_tintOf(account.Id)))],
                _accountList.Sum(account => account.Unread))
            {
                IsActive = scope.IsAll,
            }
            : null;
        if (all is not null && AllAccounts is { } current && current.TintKeys.SequenceEqual(all.TintKeys))
        {
            current.UpdateUnread(all);
            current.IsActive = all.IsActive;
        }
        else
        {
            AllAccounts = all;
        }

        Raise(nameof(ShowsAllAccounts));
    }

    private void BuildSidebar()
    {
        var scope = Navigation.Scope;
        (SidebarTitle, SidebarSubtitle) = scope.Account is { } id && _accountList.FirstOrDefault(a => a.Id == id) is { } current
            ? (current.Name, current.Email)
            : scope.IsView
                ? (ViewName(scope), $"{_accountList.Count(account => scope.Includes(account.Id))} accounts")
                : ("All accounts", $"{_accountList.Count} Gmail accounts");

        var items = new List<SidebarItemViewModel>();
        foreach (var item in _source.Mailboxes())
        {
            items.Add(MailboxEntry(item, scope));
        }

        // Favourites, then labels (one account) or labels by account (all accounts).
        var allLabels = _accountList.ToDictionary(a => a.Id, a => _source.Labels(a.Id));
        var favorites = allLabels.Values.SelectMany(labels => labels).Where(label => label.IsFavorite && scope.Includes(label.Account)).ToList();
        var first = true;
        if (favorites.Count > 0)
        {
            items.Add(Title("Favorites", first));
            first = false;
            items.AddRange(favorites.Select(label => LabelItem(label, showsDot: true)));
        }

        if (scope.Account is { } single)
        {
            items.Add(Title("Labels", first));
            items.AddRange(allLabels[single].Select(label => LabelItem(label, showsDot: false)));
        }
        else
        {
            items.Add(Title("Labels by account", first));
            foreach (var account in _accountList.Where(account => scope.Includes(account.Id)))
            {
                var labels = allLabels[account.Id];
                var expanded = _expandedAccounts.Contains(account.Id);
                items.Add(new SidebarItemViewModel
                {
                    Kind = SidebarItemKind.AccountGroup,
                    Title = account.Name,
                    AccountTintKey = TintKeys.For(_tintOf(account.Id)),
                    IsExpanded = expanded,
                    CountText = expanded ? null : $"{labels.Count} labels",
                    Account = account.Id,
                    AutomationName = $"{account.Name} labels, {(expanded ? "expanded" : "collapsed")}",
                });
                if (expanded)
                {
                    items.AddRange(labels.Select(label => LabelItem(label, showsDot: false)));
                }
            }
        }

        // A refresh that only changes counts (a conversation was read, mail arrived) updates the lines in place: the sidebar is not replaced.
        if (_sidebarItems.Count == items.Count && items.Select((item, index) => _sidebarItems[index].IsSameLine(item)).All(same => same))
        {
            for (var index = 0; index < items.Count; index++)
            {
                _sidebarItems[index].UpdateCounts(items[index]);
            }

            return;
        }

        SidebarItems = items;
    }

    private static SidebarItemViewModel Title(string text, bool first) => new()
    {
        Kind = SidebarItemKind.SectionTitle,
        Title = text,
        SpaceBefore = !first,
        AutomationName = text,
    };

    private SidebarItemViewModel MailboxEntry(MailboxItem item, AccountScope scope)
    {
        var mailbox = MailboxSelection.System(item.Mailbox);
        string? plain = null;
        IReadOnlyList<TintedCount> tinted = [];
        if (item.Mailbox.ShowsPerAccountCounts() && scope.Account is null)
        {
            tinted =
            [
                .. item.Counts
                    .Where(count => scope.Includes(count.Account) && Counts.Sidebar(count.Count) is not null)
                    .Select(count => new TintedCount(Counts.Sidebar(count.Count)!, TintKeys.For(_tintOf(count.Account)))),
            ];
        }
        else
        {
            var value = scope.IsAll ? item.Total : item.Counts.Where(count => scope.Includes(count.Account)).Sum(count => count.Count);
            plain = Counts.Sidebar(value);
        }

        return new SidebarItemViewModel
        {
            Kind = SidebarItemKind.Mailbox,
            Title = item.Mailbox.Title(),
            Glyph = GlyphOf(item.Mailbox),
            IsSelected = Navigation.Mailbox == mailbox,
            CountText = plain,
            TintedCounts = tinted,
            Mailbox = mailbox,
            AutomationName = plain is null && tinted.Count == 0 ? item.Mailbox.Title() : $"{item.Mailbox.Title()}, {plain ?? string.Join(' ', tinted.Select(t => t.Text))}",
        };
    }

    private SidebarItemViewModel LabelItem(SidebarLabel label, bool showsDot)
    {
        var mailbox = MailboxSelection.Label(label.Account, label.Id);
        var count = Counts.Sidebar(label.Unread);
        return new SidebarItemViewModel
        {
            Kind = SidebarItemKind.Label,
            Title = label.Name,
            Depth = label.Depth,
            ColorHex = label.ColorHex,
            CountText = count,
            AccountTintKey = showsDot ? TintKeys.For(_tintOf(label.Account)) : null,
            IsSelected = Navigation.Mailbox == mailbox,
            Mailbox = mailbox,
            Account = label.Account,
            AutomationName = count is null ? $"Label {label.Name}" : $"Label {label.Name}, {count}",
        };
    }

    private static SidebarGlyph GlyphOf(SystemMailbox mailbox) => mailbox switch
    {
        SystemMailbox.Inbox => SidebarGlyph.Inbox,
        SystemMailbox.Starred => SidebarGlyph.Starred,
        SystemMailbox.Snoozed => SidebarGlyph.Snoozed,
        SystemMailbox.Sent => SidebarGlyph.Sent,
        SystemMailbox.Drafts => SidebarGlyph.Drafts,
        SystemMailbox.AllMail => SidebarGlyph.AllMail,
        SystemMailbox.Spam => SidebarGlyph.Spam,
        SystemMailbox.Trash => SidebarGlyph.Trash,
        _ => SidebarGlyph.None,
    };

    private string ViewName(AccountScope scope) => _viewStore.Views.FirstOrDefault(view => view.Id == scope.View)?.Name ?? "View";

    private string LabelName(AccountId account, string labelId) =>
        _source.Labels(account).FirstOrDefault(label => label.Id == labelId)?.Name ?? "Label";
}
