using GNative.Desktop.Shell;
using Microsoft.UI.Xaml.Controls;

namespace GNative.App.Shell;

/// <summary>
/// Turns the app's menus (<see cref="MenuBarModel"/>) into WinUI flyouts. The keys are shown, not registered here: the shell owns the
/// accelerators (an item inside a closed flyout would not receive them), so a key works whether or not the menu was ever opened.
/// </summary>
internal static class MenuFlyoutBuilder
{
    public static void FillMenu(MenuFlyout flyout, MenuBarModel model, MenuCommandCenter center)
    {
        flyout.Items.Clear();
        foreach (var menu in model.Menus)
        {
            flyout.Items.Add(SubItem(menu, center));
        }
    }

    public static void FillGroup(MenuFlyout flyout, MenuGroupNode group, MenuCommandCenter center)
    {
        flyout.Items.Clear();
        foreach (var node in group.Items)
        {
            flyout.Items.Add(Convert(node, center));
        }
    }

    private static MenuFlyoutSubItem SubItem(MenuGroupNode group, MenuCommandCenter center)
    {
        var sub = new MenuFlyoutSubItem { Text = group.Title };
        foreach (var node in group.Items)
        {
            sub.Items.Add(Convert(node, center));
        }

        return sub;
    }

    private static MenuFlyoutItemBase Convert(MenuNode node, MenuCommandCenter center) => node switch
    {
        MenuSeparatorNode => new MenuFlyoutSeparator(),
        MenuGroupNode group => SubItem(group, center),
        MenuItemNode item => Item(item, center),
        _ => throw new InvalidOperationException("Unknown menu node."),
    };

    private static MenuFlyoutItem Item(MenuItemNode node, MenuCommandCenter center)
    {
        var item = new MenuFlyoutItem
        {
            Text = node.Title,
            IsEnabled = node.IsEnabled,
            KeyboardAcceleratorTextOverride = node.StrokeText ?? string.Empty,
        };
        var command = node.Command;
        item.Click += (_, _) => center.Perform(command);
        return item;
    }
}
