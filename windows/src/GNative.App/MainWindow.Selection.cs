using GNative.App.Controls;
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

    private void InitializeSelection()
    {
        // handledEventsToo: the item has already taken the press (it selects) when the list's handler runs.
        ThreadList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(ThreadList_PointerPressed), handledEventsToo: true);
        AddListKey(VirtualKey.A, VirtualKeyModifiers.Control, ViewModel.CheckAllLoaded);
        AddListKey(VirtualKey.Escape, VirtualKeyModifiers.None, () =>
        {
            if (ViewModel.CheckedCount > 0)
            {
                ViewModel.ClearChecked();
            }
        });
        AddListKey(VirtualKey.Delete, VirtualKeyModifiers.None, TrashSelection);
        AddListKey(VirtualKey.Back, VirtualKeyModifiers.None, TrashSelection);

        _bulk = new BulkSelectionControl { Visibility = Visibility.Collapsed };
        Grid.SetRow(_bulk, 1);
        _bulk.ActionRequested += (_, action) => _ = ViewModel.ActAsync(action);
        _bulk.KeyboardAccelerators.Add(ListAccelerator(VirtualKey.Escape, VirtualKeyModifiers.None, ViewModel.ClearChecked));
        // The reader's grid is not the parent of ReaderHost yet while the window is constructed: mount on the first load.
        Root.Loaded += (_, _) =>
        {
            if (_bulk.Parent is null && ReaderHost.Parent is Grid reader)
            {
                reader.Children.Add(_bulk);
            }
        };

        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainWindowViewModel.HasBulkSelection) or nameof(MainWindowViewModel.BulkTitle))
            {
                UpdateBulkPanel();
            }
        };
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
        if (!ctrl && !shift)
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
