using GNative.App.Theming;
using GNative.Desktop.Design;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace GNative.App.Shell;

/// <summary>A window without frame or title bar, on top, out of Alt+Tab and the taskbar: the base of the tray menu and the code HUD.</summary>
internal static class BorderlessWindow
{
    /// <summary>Makes <paramref name="window"/> a popup. A HUD must not take the focus; a menu must (it closes when it loses it).</summary>
    public static nint Configure(Window window, bool takesFocus)
    {
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        window.AppWindow.SetPresenter(presenter);
        window.AppWindow.IsShownInSwitchers = false;
        var hwnd = WindowNative.GetWindowHandle(window);
        StripFrame(hwnd);
        var style = (ShellNative.GetWindowLongPtr(hwnd, ShellNative.GwlExStyle) & ~ShellNative.WsExEdges) | ShellNative.WsExToolWindow | ShellNative.WsExTopmost;
        if (!takesFocus)
        {
            style |= ShellNative.WsExNoActivate;
        }

        _ = ShellNative.SetWindowLongPtr(hwnd, ShellNative.GwlExStyle, style);
        var corners = ShellNative.DwmwcpRound;
        _ = ShellNative.DwmSetWindowAttribute(hwnd, ShellNative.DwmwaWindowCornerPreference, ref corners, sizeof(int));
        var none = ShellNative.DwmColorNone;
        _ = ShellNative.DwmSetWindowAttribute(hwnd, ShellNative.DwmwaBorderColor, ref none, sizeof(int));
        return hwnd;
    }

    /// <summary>Removes what is left of the frame (the presenter puts a thin one back when the window is shown).</summary>
    public static void StripFrame(nint hwnd) =>
        _ = ShellNative.SetWindowLongPtr(hwnd, ShellNative.GwlStyle, ShellNative.GetWindowLongPtr(hwnd, ShellNative.GwlStyle) & ~ShellNative.WsFrame);

    /// <summary>The scale of the monitor the window is on (1.0 at 96 DPI).</summary>
    public static double ScaleOf(nint hwnd)
    {
        var dpi = ShellNative.GetDpiForWindow(hwnd);
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    /// <summary>Moves the window to the monitor of <paramref name="point"/>, sizes it in device-independent pixels there and returns the scale and the work area.</summary>
    public static (double Scale, RectInt32 WorkArea) PlaceOnMonitorOf(Window window, nint hwnd, PointInt32 point, double width, double height)
    {
        var area = DisplayArea.GetFromPoint(point, DisplayAreaFallback.Nearest);
        // The window takes its DPI from the monitor it is on: move first, then size.
        window.AppWindow.Move(new PointInt32(area.WorkArea.X, area.WorkArea.Y));
        var scale = ScaleOf(hwnd);
        window.AppWindow.Resize(new SizeInt32((int)Math.Round(width * scale), (int)Math.Round(height * scale)));
        return (scale, area.WorkArea);
    }

    // Small builders shared by the two popups (colours come from the theme tokens).

    /// <summary>
    /// The card of a popup: an opaque base (the border token is translucent and would show the window's own backdrop through it)
    /// with the 1 px border drawn over it.
    /// </summary>
    public static Border Card(UIElement content, ElementTheme theme) => new()
    {
        Background = Brush(GnToken.BgRaised, theme),
        RequestedTheme = theme,
        Child = new Border
        {
            BorderBrush = Brush(GnToken.Border, theme),
            BorderThickness = new Thickness(1),
            Child = content,
        },
    };

    public static Brush Brush(GnToken token, ElementTheme theme) => ThemeResources.Brush(token, theme);

    public static TextBlock Text(string text, double size, GnToken token, ElementTheme theme, bool mono = false, bool semibold = false)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            Foreground = Brush(token, theme),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = semibold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        };
        if (mono)
        {
            block.FontFamily = new FontFamily((string)Application.Current.Resources["GnMono"]);
        }

        return block;
    }

    public static FontIcon Icon(string glyph, double size, GnToken token, ElementTheme theme) => new()
    {
        Glyph = glyph,
        FontFamily = new FontFamily((string)Application.Current.Resources["GnIcons"]),
        FontSize = size,
        Foreground = Brush(token, theme),
    };

    public static UIElement Separator(ElementTheme theme) => new Microsoft.UI.Xaml.Shapes.Rectangle
    {
        Height = 1,
        Margin = new Thickness(8, 4, 8, 4),
        Fill = Brush(GnToken.Border, theme),
    };
}
