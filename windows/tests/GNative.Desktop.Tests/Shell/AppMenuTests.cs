using GNative.Desktop.Mail;
using GNative.Desktop.Shell;

namespace GNative.Desktop.Tests.Shell;

/// <summary>Ported from AppMenuTests in SystemExtrasTests.swift, against the test tables (Ctrl for the command key).</summary>
public class AppMenuTests
{
    [Fact]
    public void NoSetHasTwoCommandsOnOneMenuKeyOrAReservedKey()
    {
        foreach (var (name, table) in DefaultShortcuts.All())
        {
            Assert.True(table.Collisions().Count == 0, name);
        }
    }

    [Fact]
    public void ACollisionIsFound()
    {
        var clash = new BindingTable(
            [
                new ShellBinding(AppCommand.Reply, new ShellStroke("r", ShellModifiers.Ctrl)),
                new ShellBinding(AppCommand.Forward, new ShellStroke("r", ShellModifiers.Ctrl)),
                new ShellBinding(AppCommand.Archive, new ShellStroke("c", ShellModifiers.Ctrl)),
            ],
            usesSingleKeys: false);
        Assert.Equal(
            [new ShellStroke("r", ShellModifiers.Ctrl), new ShellStroke("c", ShellModifiers.Ctrl)],
            clash.Collisions());
    }

    [Fact]
    public void TheFixedMenuKeysClashWithNothing()
    {
        var fixedStrokes = AppMenu.FixedStrokes.Select(entry => entry.Stroke).ToList();
        Assert.Equal(fixedStrokes.Count, fixedStrokes.Distinct().Count());
        Assert.Equal(AppMenu.FixedStrokes.Count, AppMenu.FixedStrokes.Select(entry => entry.Command).Distinct().Count());
        foreach (var (name, table) in DefaultShortcuts.All())
        {
            foreach (var (command, stroke) in AppMenu.FixedStrokes)
            {
                Assert.False(table.IsMenuStrokeBound(stroke), name + ": " + command + " " + stroke);
            }
        }
    }

    [Fact]
    public void MenuKeysComeFromTheChosenSet()
    {
        Assert.Equal(new ShellStroke("r", ShellModifiers.Ctrl), DefaultShortcuts.Gnative().MenuStroke(AppCommand.Reply));
        Assert.Null(DefaultShortcuts.Gnative().MenuStroke(AppCommand.NextConversation));
        Assert.Equal(new ShellStroke("]", ShellModifiers.Ctrl), DefaultShortcuts.Apple().MenuStroke(AppCommand.NextConversation));
        Assert.Equal(new ShellStroke("a", ShellModifiers.Ctrl | ShellModifiers.Alt), DefaultShortcuts.Gmail().MenuStroke(AppCommand.Archive));
    }

    [Fact]
    public void GmailSingleKeysAndChordsAreNeverMenuKeys()
    {
        var gmail = DefaultShortcuts.Gmail();
        var menuKeys = gmail.Bindings.Select(binding => gmail.MenuStroke(binding.Command)).Where(stroke => stroke is not null);
        Assert.All(menuKeys, stroke => Assert.NotEqual(ShellModifiers.None, stroke!.Value.Modifiers));
        Assert.Equal(new ShellStroke("1", ShellModifiers.Alt), gmail.MenuStroke(AppCommand.GoInbox));
    }

    [Fact]
    public void AccountKeysExistInEverySet()
    {
        foreach (var (_, table) in DefaultShortcuts.All())
        {
            for (var number = 1; number <= 9; number++)
            {
                Assert.Equal(
                    new ShellStroke(number.ToString(System.Globalization.CultureInfo.InvariantCulture), ShellModifiers.Ctrl),
                    table.MenuStroke(AppCommand.SwitchAccount(number)));
            }

            Assert.Equal(new ShellStroke("0", ShellModifiers.Ctrl), table.MenuStroke(AppCommand.ShowAllAccounts));
        }
    }

    [Fact]
    public void GoToFolderAndTrashHaveTheirMenuKeysInEverySet()
    {
        foreach (var (name, table) in DefaultShortcuts.All())
        {
            Assert.Equal(new ShellStroke("o", ShellModifiers.Ctrl | ShellModifiers.Shift), table.MenuStroke(AppCommand.GoToFolder));
            Assert.Equal(new ShellStroke(ShellStroke.Backspace, ShellModifiers.Ctrl), table.MenuStroke(AppCommand.Trash));
            Assert.NotNull(name);
        }
    }

    [Fact]
    public void TheKeyIsShownAsWindowsShowsIt()
    {
        Assert.Equal("Ctrl+Shift+R", new ShellStroke("r", ShellModifiers.Ctrl | ShellModifiers.Shift).Display());
        Assert.Equal("Ctrl+Alt+A", new ShellStroke("a", ShellModifiers.Ctrl | ShellModifiers.Alt).Display());
        Assert.Equal("Ctrl+Backspace", new ShellStroke(ShellStroke.Backspace, ShellModifiers.Ctrl).Display());
        Assert.Equal("Ctrl+Alt+Shift+U", new ShellStroke("U", ShellModifiers.Ctrl | ShellModifiers.Alt | ShellModifiers.Shift).Display());
    }

    // The menus themselves

    private static MenuBarModel Build(IShortcutSource set, MenuCommandCenter center, params string[] accounts) => AppMenu.Build(set, center, accounts);

    [Fact]
    public void TheMenuBarHasTheSevenMenusInOrder()
    {
        var model = Build(DefaultShortcuts.Gnative(), new MenuCommandCenter());
        Assert.Equal(["File", "Edit", "Format", "View", "Go", "Message", "Help"], model.Menus.Select(menu => menu.Title));
    }

    [Fact]
    public void AnItemIsOnOnlyWhileSomethingCanDoIt()
    {
        var center = new MenuCommandCenter();
        var before = Build(DefaultShortcuts.Gnative(), center).AllItems().First(item => item.Command == AppCommand.GoInbox);
        Assert.False(before.IsEnabled);
        Assert.Equal("Alt+1", before.StrokeText);

        center.Register(AppCommand.GoInbox, () => { });
        var after = Build(DefaultShortcuts.Gnative(), center);
        Assert.True(after.AllItems().First(item => item.Command == AppCommand.GoInbox).IsEnabled);
        // Only the enabled item claims its key: a disabled one never swallows a key a view uses for something else.
        Assert.Equal([(new ShellStroke("1", ShellModifiers.Alt), AppCommand.GoInbox)], after.Accelerators());
    }

    [Fact]
    public void ChangingTheSetChangesTheKeysNotTheItems()
    {
        var center = new MenuCommandCenter();
        center.Register(AppCommand.NextConversation, () => { });
        var gnative = Build(DefaultShortcuts.Gnative(), center).AllItems().Single(item => item.Command == AppCommand.NextConversation);
        var apple = Build(DefaultShortcuts.Apple(), center).AllItems().Single(item => item.Command == AppCommand.NextConversation);
        Assert.Null(gnative.Stroke);
        Assert.Equal("Ctrl+]", apple.StrokeText);
    }

    [Fact]
    public void IndentGivesItsKeyToAppleMailsNextConversation()
    {
        var indent = (AppMenu.Build(DefaultShortcuts.Gnative(), new MenuCommandCenter(), []).Menus.Single(menu => menu.Title == "Format")
            .Items.OfType<MenuGroupNode>().Single(group => group.Title == "Indentation")).Items.OfType<MenuItemNode>().First();
        Assert.Equal("Ctrl+]", indent.StrokeText);
        var apple = (AppMenu.Build(DefaultShortcuts.Apple(), new MenuCommandCenter(), []).Menus.Single(menu => menu.Title == "Format")
            .Items.OfType<MenuGroupNode>().Single(group => group.Title == "Indentation")).Items.OfType<MenuItemNode>().First();
        Assert.Null(apple.Stroke);
    }

    [Fact]
    public void TheGoMenuListsAtMostNineAccountsWithTheirKeys()
    {
        var names = Enumerable.Range(1, 11).Select(number => "Account " + number).ToArray();
        var go = Build(DefaultShortcuts.Gnative(), new MenuCommandCenter(), names).Menus.Single(menu => menu.Title == "Go");
        var accounts = go.AllItems().Where(item => item.Command.Id.StartsWith("switchAccount.", StringComparison.Ordinal)).ToList();
        Assert.Equal(9, accounts.Count);
        Assert.Equal("Account 1", accounts[0].Title);
        Assert.Equal("Ctrl+9", accounts[8].StrokeText);
        Assert.Contains(go.AllItems(), item => item.Command == AppCommand.ShowAllAccounts && item.StrokeText == "Ctrl+0");
    }

    [Fact]
    public void EveryCommandAppearsOnceInTheMenus()
    {
        var items = Build(DefaultShortcuts.Gnative(), new MenuCommandCenter(), "A").AllItems().ToList();
        Assert.Equal(items.Count, items.Select(item => item.Command).Distinct().Count());
    }

    [Fact]
    public void TheFilterSubmenuNamesTheFourFilters()
    {
        var view = Build(DefaultShortcuts.Gnative(), new MenuCommandCenter()).Menus.Single(menu => menu.Title == "View");
        var filter = view.Items.OfType<MenuGroupNode>().Single(group => group.Title == "Filter");
        Assert.Equal(
            [AppCommand.Filter(ListFilter.Unread), AppCommand.Filter(ListFilter.Starred), AppCommand.Filter(ListFilter.HasFiles), AppCommand.Filter(ListFilter.All)],
            filter.AllItems().Select(item => item.Command));
    }

    [Fact]
    public void TheConversationContextMenuSharesItemsAndRulesWithTheMenuBar()
    {
        var center = new MenuCommandCenter();
        center.Register(AppCommand.Archive, () => { });
        var context = AppMenu.ThreadContextMenu(DefaultShortcuts.Gnative(), center);
        Assert.Equal(
            ["Reply", "Reply All", "Forward", "Archive", "Move to Trash", "Mark as Unread", "Add Star", "Edit Labels…", "Move to…", "Open in New Window"],
            context.AllItems().Select(item => item.Title));
        Assert.Equal([AppCommand.Archive], context.AllItems().Where(item => item.IsEnabled).Select(item => item.Command));
        Assert.Equal("Ctrl+Alt+A", context.AllItems().First(item => item.Command == AppCommand.Archive).StrokeText);
    }

    [Fact]
    public void HelpLinksPointToThePublicPages()
    {
        foreach (var link in Enum.GetValues<HelpLink>())
        {
            Assert.Equal("https", HelpLinks.Address(link).Scheme);
            Assert.Equal("github.com", HelpLinks.Address(link).Host);
        }
    }
}

public class MenuCommandCenterTests
{
    [Fact]
    public void ACommandIsEnabledOnlyWhileAHandlerIsRegistered()
    {
        var center = new MenuCommandCenter();
        var ran = 0;
        Assert.False(center.Perform(AppCommand.Archive));
        center.Register(AppCommand.Archive, () => ran++);
        Assert.True(center.IsEnabled(AppCommand.Archive));
        Assert.True(center.Perform(AppCommand.Archive));
        center.Unregister(AppCommand.Archive);
        Assert.False(center.Perform(AppCommand.Archive));
        Assert.Equal(1, ran);
    }

    [Fact]
    public void AConditionTurnsTheItemOffWithoutRemovingTheHandler()
    {
        var center = new MenuCommandCenter();
        var selected = false;
        var ran = 0;
        center.Register(AppCommand.Trash, () => ran++, () => selected);
        Assert.False(center.IsEnabled(AppCommand.Trash));
        Assert.False(center.Perform(AppCommand.Trash));
        selected = true;
        Assert.True(center.Perform(AppCommand.Trash));
        Assert.Equal(1, ran);
        Assert.True(center.IsRegistered(AppCommand.Trash));
    }

    [Fact]
    public void ChangedFiresWhenTheSetOfHandlersChanges()
    {
        var center = new MenuCommandCenter();
        var changes = 0;
        center.Changed += (_, _) => changes++;
        center.Register(AppCommand.Reply, () => { });
        center.Register(AppCommand.Reply, () => { });
        center.Unregister(AppCommand.Reply);
        center.Unregister(AppCommand.Reply);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void TheNewestHandlerWins()
    {
        var center = new MenuCommandCenter();
        var log = new List<string>();
        center.Register(AppCommand.Reply, () => log.Add("first"));
        center.Register(AppCommand.Reply, () => log.Add("second"));
        _ = center.Perform(AppCommand.Reply);
        Assert.Equal(["second"], log);
    }
}
