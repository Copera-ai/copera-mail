#if GN_BENCH
#pragma warning disable CA2007 // The harness is UI code: every await must resume on the UI thread, so ConfigureAwait(false) is wrong here.
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using GNative.Core.Mail;
using GNative.Desktop.ViewModels;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

namespace GNative.App.Bench;

/// <summary>
/// SW-90 scenario (<c>--bench RESULT.json --bench-markread</c>): clicks an unread conversation with the real mouse and, as the live store does,
/// marks it read and refreshes the view model 150 ms later. Meanwhile the window is captured back to back: each frame records how many rows the
/// list holds and shows, how much of the list is drawn and what the view model did (collection events, property changes).
/// </summary>
internal sealed partial class ListBench
{
    public static bool MarkReadRequested() => Environment.GetCommandLineArgs().Contains("--bench-markread", StringComparer.OrdinalIgnoreCase);

    private async Task MarkReadAsync()
    {
        _result["startedAt"] = DateTime.Now.ToString("s", CultureInfo.InvariantCulture);
        var events = new List<string>();
        var clock = Stopwatch.StartNew();
        ((INotifyCollectionChanged)_vm.Entries).CollectionChanged += (_, args) => events.Add($"{clock.ElapsedMilliseconds} entries {args.Action}");
        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainWindowViewModel.Entries) or nameof(MainWindowViewModel.SidebarItems) or nameof(MainWindowViewModel.Accounts)
                or nameof(MainWindowViewModel.SelectedThread) or nameof(MainWindowViewModel.ListState))
            {
                events.Add($"{clock.ElapsedMilliseconds} vm {args.PropertyName}");
            }
        };
        try
        {
            // The rows may have been realized before the harness hooked the list: do not wait for a first bind that already happened.
            _ = await Task.WhenAny(_firstThread.Task, Task.Delay(4000));
            await IdleAsync();
            await RenderedAsync();
            await Task.Delay(1500);
            for (var attempt = 0; attempt < 5 && BenchNative.ForegroundWindow() != _hwnd; attempt++)
            {
                BenchNative.Foreground(_hwnd);
                await Task.Delay(600);
            }

            if (Environment.GetCommandLineArgs().Contains("--scroll"))
            {
                // A scrolled list (the first visible row is not the first row) is the case where the panel keeps the rows in view while items change.
                var (lx, ly, lw, lh) = ScreenBounds(_list);
                BenchNative.MoveTo((int)(lx + (lw / 2)), (int)(ly + (lh / 2)));
                await Task.Delay(300);
                for (var notch = 0; notch < 3; notch++)
                {
                    BenchNative.WheelNotches(-1);
                    await Task.Delay(60);
                }

                await Task.Delay(1200);
            }

            var unread = VisibleRows().Where(row => row.Key is { } key && _vm.Entries.Any(entry => entry.Key == key && entry.Row!.IsUnread)).ToList();
            _result["scrollOffset"] = Descendants(_list).OfType<Microsoft.UI.Xaml.Controls.ScrollViewer>().First().VerticalOffset;
            var target = unread.First();
            var key = target.Key!.Value;
            var frames = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_outPath))!, "frames");
            Directory.CreateDirectory(frames);
            _result["target"] = key.ThreadId;
            _result["rowsBefore"] = _list.Items.Count;
            var samples = new List<Dictionary<string, object?>>();
            using var stop = new CancellationTokenSource();
            var capture = CaptureAsync(frames, samples, clock, stop.Token);
            await Task.Delay(300);
            events.Add($"{clock.ElapsedMilliseconds} click");
            await BenchNative.ClickAsync(target.X, target.Y);
            await Task.Delay(150);
            events.Add($"{clock.ElapsedMilliseconds} markread+refresh");
            _source.MarkRead(key);
            _vm.Refresh();
            _result["bindsBeforeBurst"] = _binds;
            // The live source refreshes the window on every sync status change that follows a mark-as-read (about 35 times in 3 s in the
            // service tests), so the harness does the same.
            for (var burst = 0; burst < (Environment.GetCommandLineArgs().Contains("--burst") ? 40 : 0); burst++)
            {
                await Task.Delay(70);
                _vm.Refresh();
                if (Environment.GetCommandLineArgs().Contains("--reassign"))
                {
                    // What the x:Bind of ItemsSource did on every refresh before: the same instance is assigned again.
                    _list.ItemsSource = _vm.Entries;
                }
            }

            await Task.Delay(2500);
            stop.Cancel();
            await capture;
            _result["bindsAfterBurst"] = _binds;
            _result["samples"] = samples;
            _result["events"] = events;
            _result["selectedAfter"] = _vm.Navigation.SelectedThread?.ThreadId;
        }
#pragma warning disable CA1031 // The harness must report any failure in the result file, whatever its type.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _result["error"] = exception.GetType().FullName + ": " + exception.Message;
        }

        File.WriteAllText(_outPath, JsonSerializer.Serialize(_result, JsonOptions));
        _window.Close();
    }

    private async Task CaptureAsync(string frames, List<Dictionary<string, object?>> samples, Stopwatch clock, CancellationToken stop)
    {
        var index = 0;
        while (!stop.IsCancellationRequested)
        {
            var at = clock.ElapsedMilliseconds;
            var bitmap = new RenderTargetBitmap();
            await bitmap.RenderAsync(_root);
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            var width = bitmap.PixelWidth;
            var scale = _root.XamlRoot.RasterizationScale;
            var origin = _list.TransformToVisual(_root).TransformPoint(new Windows.Foundation.Point(0, 0));
            var left = (int)(origin.X * scale);
            var top = (int)(origin.Y * scale);
            var right = Math.Min(width, left + (int)(_list.ActualWidth * scale));
            var bottom = Math.Min(bitmap.PixelHeight, top + (int)(_list.ActualHeight * scale));
            var ink = 0;
            var rowsOfInk = 0;
            for (var y = top; y < bottom; y += 2)
            {
                var lineInk = false;
                for (var x = left; x < right; x += 2)
                {
                    var offset = ((y * width) + x) * 4;
                    var reference = ((top * width) + left) * 4;
                    if (pixels[offset] != pixels[reference] || pixels[offset + 1] != pixels[reference + 1] || pixels[offset + 2] != pixels[reference + 2])
                    {
                        ink++;
                        lineInk = true;
                    }
                }

                if (lineInk)
                {
                    rowsOfInk++;
                }
            }

            samples.Add(new Dictionary<string, object?>
            {
                ["t"] = at,
                ["frame"] = index,
                ["items"] = _list.Items.Count,
                ["realized"] = CountItems(),
                ["realizedRows"] = Descendants(_list).OfType<Controls.ThreadRowControl>().Count(),
                ["selectedIndex"] = _list.SelectedIndex,
                ["inkPixels"] = ink,
                ["inkLines"] = rowsOfInk,
                ["readerEmptyShown"] = _vm.HasNoSelection,
                ["listState"] = _vm.ListState.ToString(),
            });
            if (index % 3 == 0)
            {
                await using var stream = File.Create(Path.Combine(frames, $"f{index:000}_{at}ms.png"));
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream.AsRandomAccessStream());
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)width, (uint)bitmap.PixelHeight, 96, 96, pixels);
                await encoder.FlushAsync();
            }

            index++;
        }
    }
}
#endif
