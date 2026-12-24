using GNative.App.Theming;
using GNative.Desktop.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Text;

namespace GNative.App.Reader;

/// <summary>"Show Original": the message as Gmail sent it, read-only and selectable (View Source of the Mac).</summary>
internal sealed class RawSourceWindow : Window
{
    private const int MaxCharacters = 2_000_000;

    public RawSourceWindow(string source, ElementTheme theme)
    {
        ArgumentNullException.ThrowIfNull(source);
        Title = "Original message";
        var box = new TextBox
        {
            Text = source.Length > MaxCharacters ? source[..MaxCharacters] + "\r\n[Cut: the message is longer than this view shows.]" : source,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            BorderThickness = new Thickness(0),
            Background = ThemeResources.Brush(GnToken.BgSurface, theme),
            Foreground = ThemeResources.Brush(GnToken.Text, theme),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        var root = new Grid { RequestedTheme = theme };
        root.Children.Add(box);
        Content = root;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(900, 700));
    }
}
