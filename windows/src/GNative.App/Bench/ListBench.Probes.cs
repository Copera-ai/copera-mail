#if GN_BENCH
#pragma warning disable CA2007 // The harness is UI code: every await must resume on the UI thread, so ConfigureAwait(false) is wrong here.
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GNative.App.Controls;
using GNative.Core.Mail;
using GNative.Desktop.Mail;
using GNative.Desktop.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace GNative.App.Bench;

internal sealed partial class ListBench
{
    private Dictionary<string, object?> Snapshot()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        using var process = Process.GetCurrentProcess();
        var scroller = Descendants(_list).OfType<ScrollViewer>().FirstOrDefault();
        return new Dictionary<string, object?>
        {
            ["privateMb"] = Math.Round(process.PrivateMemorySize64 / 1048576.0, 1),
            ["workingSetMb"] = Math.Round(process.WorkingSet64 / 1048576.0, 1),
            ["managedMb"] = Math.Round(GC.GetTotalMemory(true) / 1048576.0, 1),
            ["realizedItems"] = CountItems(),
            ["realizedRows"] = Descendants(_list).OfType<ThreadRowControl>().Count(),
            ["entries"] = _vm.Entries.Count,
            ["scrollableHeight"] = Math.Round(scroller?.ScrollableHeight ?? 0),
        };
    }

    private int CountItems() => Descendants(_list).OfType<ListViewItem>().Count();

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var nested in Descendants(child))
            {
                yield return nested;
            }
        }
    }

    private (double X, double Y, double W, double H) ScreenBounds(FrameworkElement element)
    {
        var point = element.TransformToVisual(_root).TransformPoint(new Point(0, 0));
        var scale = _root.XamlRoot.RasterizationScale;
        var (ox, oy) = BenchNative.ClientOrigin(_hwnd);
        return (ox + (point.X * scale), oy + (point.Y * scale), element.ActualWidth * scale, element.ActualHeight * scale);
    }

    private Button? FindButton(FrameworkElement scope, string name, bool railOnly)
    {
        var pattern = new Regex("^" + Regex.Escape(name) + "(, .*)?$", RegexOptions.None, TimeSpan.FromSeconds(1));
        var railWidth = 76 * _root.XamlRoot.RasterizationScale;
        var (rootX, _, _, _) = ScreenBounds(_root);
        return Descendants(scope).OfType<Button>().FirstOrDefault(button =>
            pattern.IsMatch(AutomationProperties.GetName(button) ?? string.Empty)
            && (!railOnly || ScreenBounds(button).X - rootX < railWidth));
    }

    /// <summary>Realized thread rows fully inside the list, top to bottom, as (screen centre, key).</summary>
    private List<(int X, int Y, ThreadKey? Key, double ListY)> VisibleRows()
    {
        var (lx, ly, lw, lh) = ScreenBounds(_list);
        var scale = _root.XamlRoot.RasterizationScale;
        var rows = new List<(int X, int Y, ThreadKey? Key, double ListY)>();
        foreach (var item in Descendants(_list).OfType<ListViewItem>())
        {
            if (item.Content is not ThreadListEntry entry || item.ActualHeight == 0)
            {
                continue;
            }

            var (x, y, w, h) = ScreenBounds(item);
            if (y >= ly && y + h <= ly + lh)
            {
                rows.Add(((int)(x + (w / 2)), (int)(y + (h / 2)), entry.Thread?.Key, (y - ly) / scale));
            }
        }

        _ = lx + lw;
        rows.Sort((a, b) => a.Y.CompareTo(b.Y));
        return rows;
    }

    private (string Key, double Y) TopRow()
    {
        var first = VisibleRows().FirstOrDefault();
        return (first.Key?.ThreadId ?? "header", first.ListY);
    }

    private (int X, int Y) RowPoint(int index)
    {
        var rows = VisibleRows().Where(row => row.Key is not null).ToList();
        var row = rows[Math.Min(index, rows.Count - 1)];
        return (row.X, row.Y);
    }

    private async Task ClickRow(int index)
    {
        var (x, y) = RowPoint(index);
        await BenchNative.ClickAsync(x, y);
        await Task.Delay(400);
    }
}
#endif
