using GNative.App.Controls;
using GNative.App.Shell;
using GNative.Desktop.Design;
using GNative.Desktop.Services;
using GNative.Desktop.ViewModels;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace GNative.App;

/// <summary>
/// Several conversations and the visible actions (SW-85): Ctrl+click, Shift+click, Ctrl+A, Esc and Delete on the list, the hover buttons
/// of a row, the bulk panel in the reader area and the Archive / Move to Trash buttons of the reader toolbar. The set itself lives in
/// <see cref="MainWindowViewModel"/> and is made of stable ids; this file only turns input into calls on it.
/// </summary>
public sealed partial class MainWindow
{
    // A Ctrl or Shift click is handled on press; the list still selects the row it was pressed on, and that selection event is dropped.
    private long _swallowSelectionUntil;
    private BulkSelectionControl? _bulk;
    private BulkBarControl? _bar;

    private void InitializeSelection()
    {
        // handledEventsToo: the item has already taken the press (it selects) when the list's handler runs.
        ThreadList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(ThreadList_PointerPressed), handledEventsToo: true);
        AddListKey(VirtualKey.A, VirtualKeyModifiers.Control, ViewModel.CheckAllLoaded);
        AddListKey(VirtualKey.Escape, VirtualKeyModifiers.None, () =>
        {
            if (ViewModel.IsSelectMode || ViewModel.CheckedCount > 0)
            {
                ViewModel.Escape();
            }
        });
        AddListKey(VirtualKey.Delete, VirtualKeyModifiers.None, TrashSelection);
        AddListKey(VirtualKey.Back, VirtualKeyModifiers.None, TrashSelection);

        _bulk = new BulkSelectionControl { Visibility = Visibility.Collapsed };
        Grid.SetRow(_bulk, 1);
        _bulk.ActionRequested += (_, action) => _ = RunBulkAsync(() => ViewModel.ActAsync(action));
        _bulk.KeyboardAccelerators.Add(ListAccelerator(VirtualKey.Escape, VirtualKeyModifiers.None, ViewModel.Escape));

        // The list header's bulk bar replaces the title row (SW-92); it is the row's sibling in the list's grid.
        _bar = new BulkBarControl { Visibility = Visibility.Collapsed };
        _bar.CommandRequested += OnBulkBarCommand;
        _bar.KeyboardAccelerators.Add(ListAccelerator(VirtualKey.Escape, VirtualKeyModifiers.None, ViewModel.Escape));

        // The reader's grid is not the parent of ReaderHost yet while the window is constructed: mount on the first load.
        Root.Loaded += (_, _) =>
        {
            if (_bulk.Parent is null && ReaderHost.Parent is Grid reader)
            {
                reader.Children.Add(_bulk);
            }

            if (_bar.Parent is null && ListTitleRow.Parent is Grid header)
            {
                header.Children.Add(_bar);
            }
        };

        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainWindowViewModel.HasBulkSelection) or nameof(MainWindowViewModel.BulkTitle)
                or nameof(MainWindowViewModel.BulkCountText) or nameof(MainWindowViewModel.SelectAllState)
                or nameof(MainWindowViewModel.ShowsMarkRead) or nameof(MainWindowViewModel.ShowsMarkUnread))
            {
                UpdateBulkPanel();
            }
            else if (args.PropertyName == nameof(MainWindowViewModel.IsSelectMode))
            {
                UpdateSelectMode();
            }
        };
        Root.ActualThemeChanged += (_, _) => UpdateSelectMode();
        UpdateBulkPanel();
    }

    private void UpdateBulkPanel()
    {
        if (_bulk is null)
        {
            return;
        }

        _bulk.Title = ViewModel.BulkTitle;
        _bulk.Visibility = ViewModel.HasBulkSelection ? Visibility.Visible : Visibility.Collapsed;
        if (_bar is not null)
        {
            _bar.Update(ViewModel.BulkCountText, ViewModel.SelectAllState, ViewModel.ShowsMarkRead, ViewModel.ShowsMarkUnread);
            _bar.Visibility = ViewModel.HasBulkSelection ? Visibility.Visible : Visibility.Collapsed;
            ListTitleRow.Visibility = ViewModel.HasBulkSelection ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>The Select button of the list header: on shows the accent box and a check circle on every row.</summary>
    private void UpdateSelectMode()
    {
        var on = ViewModel.IsSelectMode;
        SelectModeIcon.Glyph = on ? "\uE73A" : "\uE739";
        SelectModeIcon.Foreground = Theming.ThemeResources.Brush(on ? GnToken.AccP : GnToken.Text2, Root.ActualTheme);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SelectModeButton, on ? "Select, on" : "Select");
        if (ThreadList.ItemsPanelRoot is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                ApplySelectMode(child as ListViewItem);
            }
        }
    }

    /// <summary>Gives a realized list item's row the list's select mode (also called when an item is realized or recycled).</summary>
    private void ApplySelectMode(ListViewItem? item)
    {
        if (item?.ContentTemplateRoot is Grid { Children.Count: > 0 } root)
        {
            foreach (var child in root.Children)
            {
                if (child is ThreadRowControl row)
                {
                    row.SelectMode = ViewModel.IsSelectMode;
                }
            }
        }
    }

    private void SelectMode_Click(object sender, RoutedEventArgs e) => ViewModel.ToggleSelectMode();

    /// <summary>Runs a bulk action (the reader pane's or the bar's), then forgets the set; select mode stays on.</summary>
    private async Task RunBulkAsync(Func<Task> act)
    {
        await UiTasks.RunAsync(act);
        ViewModel.ClearChecked();
    }

    private void OnBulkBarCommand(object? sender, BulkCommandEventArgs e)
    {
        switch (e.Command)
        {
            case BulkCommand.SelectAll:
                ViewModel.ToggleSelectAll();
                break;
            case BulkCommand.Cancel:
                ViewModel.Escape();
                break;
            case BulkCommand.MarkRead:
                _ = RunBulkAsync(() => ViewModel.ActAsync(ThreadAction.MarkRead));
                break;
            case BulkCommand.MarkUnread:
                _ = RunBulkAsync(() => ViewModel.ActAsync(ThreadAction.MarkUnread));
                break;
            case BulkCommand.Archive:
                _ = RunBulkAsync(() => ViewModel.ActAsync(ThreadAction.Archive));
                break;
            case BulkCommand.Trash:
                _ = RunBulkAsync(() => ViewModel.ActAsync(ThreadAction.Trash));
                break;
            case BulkCommand.Label:
                ShowBulkLabelPicker(e.Source, move: false);
                break;
            case BulkCommand.MoveTo:
                ShowBulkLabelPicker(e.Source, move: true);
                break;
            default:
                break;
        }
    }

    /// <summary>"Label…" and "Move to…" of the bulk bar: the labels of the first chosen conversation's account, applied to the whole set.</summary>
    private void ShowBulkLabelPicker(FrameworkElement anchor, bool move)
    {
        if (ViewModel.CheckedKeys.Count == 0)
        {
            return;
        }

        var first = ViewModel.CheckedKeys.First();

        var labels = ViewModel.LabelsOf(first.Account);
        var flyout = new MenuFlyout();
        if (labels.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem { Text = "No labels in this account", IsEnabled = false });
        }

        foreach (var label in labels)
        {
            var id = label.Id;
            var add = new MenuFlyoutItem { Text = move ? "Move to " + label.Name : "Add label " + label.Name };
            add.Click += (_, _) => _ = RunBulkAsync(() => move ? ViewModel.MoveToAsync(id) : ViewModel.SetLabelAsync(id, applied: true));
            flyout.Items.Add(add);
        }

        if (!move && labels.Count > 0)
        {
            var remove = new MenuFlyoutSubItem { Text = "Remove label" };
            foreach (var label in labels)
            {
                var id = label.Id;
                var item = new MenuFlyoutItem { Text = label.Name };
                item.Click += (_, _) => _ = RunBulkAsync(() => ViewModel.SetLabelAsync(id, applied: false));
                remove.Items.Add(item);
            }

            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(remove);
        }

        flyout.ShowAt(anchor);
    }

    private void TrashSelection()
    {
        if (ViewModel.CanAct)
        {
            _ = ViewModel.ActAsync(ThreadAction.Trash);
        }
    }

    private static KeyboardAccelerator ListAccelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action run)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            run();
            args.Handled = true;
        };
        return accelerator;
    }

    /// <summary>A key of the list itself: it works while the focus is on the list, never in a text box or in the reader.</summary>
    private void AddListKey(VirtualKey key, VirtualKeyModifiers modifiers, Action run) =>
        ThreadList.KeyboardAccelerators.Add(Accelerator(key, modifiers, run));

    private void ThreadList_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(ThreadList).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var ctrl = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        if (!ctrl && !shift && !ViewModel.IsSelectMode)
        {
            return;
        }

        var element = e.OriginalSource as DependencyObject;
        while (element is not null and not ListViewItem)
        {
            if (element is Button)
            {
                return; // A hover button acts on its row alone and never selects.
            }

            element = VisualTreeHelper.GetParent(element);
        }

        if (element is not ListViewItem { Content: ThreadListEntry { Key: { } key } })
        {
            return;
        }

        _swallowSelectionUntil = Environment.TickCount64 + 400;
        if (shift)
        {
            ViewModel.ExtendCheckedTo(key);
        }
        else
        {
            ViewModel.ToggleChecked(key);
        }
    }

    /// <summary>The list selected a row only because it was pressed with Ctrl or Shift: the view model already handled that click.</summary>
    private bool SwallowModifierSelection()
    {
        if (Environment.TickCount64 > _swallowSelectionUntil)
        {
            return false;
        }

        _swallowSelectionUntil = 0;
        SyncSelection();
        return true;
    }

    /// <summary>A hover button of a row: Archive, Move to Trash, Mark read or unread. Acts on that row only.</summary>
    private void ThreadRow_QuickAction(object? sender, QuickActionEventArgs e)
    {
        var action = e.Action switch
        {
            QuickAction.Archive => ThreadAction.Archive,
            QuickAction.Trash => ThreadAction.Trash,
            _ => e.Row.Row.IsUnread ? ThreadAction.MarkRead : ThreadAction.MarkUnread,
        };
        _ = ViewModel.ActAsync(action, [e.Row.Key]);
    }

    private void ReaderArchive_Click(object sender, RoutedEventArgs e) => _ = ViewModel.ActAsync(ThreadAction.Archive);

    private void ReaderTrash_Click(object sender, RoutedEventArgs e) => _ = ViewModel.ActAsync(ThreadAction.Trash);
}
