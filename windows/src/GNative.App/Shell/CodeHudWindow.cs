using GNative.Core.Preferences;
using GNative.App.Theming;
using GNative.Desktop.Design;
using GNative.Desktop.Shell;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace GNative.App.Shell;

/// <summary>
/// The sign-in HUD (CodeHUD.swift): a 360 wide card on the monitor of the active window, over other apps, that never takes the
/// focus. The window logic is in <see cref="HudController"/>; this only draws and places the card.
/// </summary>
internal sealed class CodeHudWindow : IHudPresenter
{
    public const double Width = 360;

    private readonly DispatcherQueue _dispatcher;
    private readonly ElementTheme _theme;
    private readonly Func<PointInt32> _anchor;
    private Window? _window;
    private nint _hwnd;
    private double _height;

    /// <param name="anchor">A point on the monitor to use: the centre of the main window.</param>
    public CodeHudWindow(DispatcherQueue dispatcher, ElementTheme theme, Func<PointInt32> anchor)
    {
        _dispatcher = dispatcher;
        _theme = theme;
        _anchor = anchor;
    }

    public void Show(HudContent content, CodeHUDPosition position, double offset, Action? onAction) =>
        _dispatcher.TryEnqueue(() => ShowCore(content, position, offset, onAction));

    public void Move(CodeHUDPosition position, double offset) => _dispatcher.TryEnqueue(() => Place(position, offset));

    public void Hide() => _dispatcher.TryEnqueue(() => _window?.AppWindow.Hide());

    private void ShowCore(HudContent content, CodeHUDPosition position, double offset, Action? onAction)
    {
        if (_window is null)
        {
            _window = new Window { Title = "Copera Mail" };
            _hwnd = BorderlessWindow.Configure(_window, takesFocus: false);
        }

        _height = HeightOf(content);
        _window.Content = Build(content, onAction);
        Place(position, offset);
        // Without activating: the user is typing somewhere else.
        _window.AppWindow.Show(false);
        BorderlessWindow.StripFrame(_hwnd);
    }

    private void Place(CodeHUDPosition position, double offset)
    {
        if (_window is null)
        {
            return;
        }

        var (scale, area) = BorderlessWindow.PlaceOnMonitorOf(_window, _hwnd, _anchor(), Width, _height);
        var pixelWidth = (int)Math.Round(Width * scale);
        var pixelHeight = (int)Math.Round(_height * scale);
        var (x, y) = HudPlacement.Origin(new PixelRect(area.X, area.Y, area.Width, area.Height), pixelWidth, pixelHeight, position, offset, scale);
        _window.AppWindow.Move(new PointInt32(x, y));
    }

    /// <summary>Code and link cards are one row; a notice grows with its text (about 38 characters a line at this width).</summary>
    private static double HeightOf(HudContent content) => content.Kind == HudKind.Notice
        ? 28 + 22 + (Math.Ceiling(content.Detail.Length / 38.0) * 18) + 4
        : 72;

    private Border Build(HudContent content, Action? onAction)
    {
        var grid = new Grid { ColumnSpacing = 14, Padding = new Thickness(14), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var ring = new Grid { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Top };
        ring.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Stroke = content.TintKey.Length == 0 ? BorderlessWindow.Brush(GnToken.Border, _theme) : ThemeResources.Brush(content.TintKey, _theme),
            StrokeThickness = 3,
            Margin = new Thickness(2),
        });
        ring.Children.Add(Icon(content));
        grid.Children.Add(ring);

        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        switch (content.Kind)
        {
            case HudKind.Code:
                texts.Children.Add(BorderlessWindow.Text(content.Source, GnFont.Hint, GnToken.Text2, _theme));
                texts.Children.Add(BorderlessWindow.Text(content.Headline, 22, GnToken.Text, _theme, mono: true, semibold: true));
                break;
            case HudKind.Link:
                texts.Children.Add(BorderlessWindow.Text(content.Source, GnFont.Hint, GnToken.Text2, _theme));
                texts.Children.Add(BorderlessWindow.Text(content.Headline, 17, GnToken.Text, _theme, semibold: true));
                break;
            default:
                texts.Children.Add(BorderlessWindow.Text(content.Headline, GnFont.Title, GnToken.Text, _theme, semibold: true));
                var detail = BorderlessWindow.Text(content.Detail, GnFont.Control, GnToken.Text2, _theme);
                detail.TextWrapping = TextWrapping.Wrap;
                detail.TextTrimming = TextTrimming.None;
                texts.Children.Add(detail);
                break;
        }

        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        if (content.ButtonText is { } buttonText)
        {
            var button = ActionButton(content, buttonText, onAction);
            Grid.SetColumn(button, 2);
            grid.Children.Add(button);
        }

        return BorderlessWindow.Card(grid, _theme);
    }

    private UIElement Icon(HudContent content)
    {
        if (content.LogoPath is { } path && File.Exists(path))
        {
            return new Border
            {
                Margin = new Thickness(6),
                CornerRadius = new CornerRadius(17),
                Child = new Image { Source = new BitmapImage(new Uri(path)), Stretch = Stretch.Uniform },
            };
        }

        if (content.Glyph == HudGlyph.Number)
        {
            var hash = BorderlessWindow.Text("#", 17, GnToken.Text2, _theme, mono: true, semibold: true);
            hash.HorizontalAlignment = HorizontalAlignment.Center;
            return hash;
        }

        var glyph = content.Glyph == HudGlyph.Document ? "\uE8A5" : "\uE724";
        var icon = BorderlessWindow.Icon(glyph, 16, GnToken.Text2, _theme);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        return icon;
    }

    private Button ActionButton(HudContent content, string text, Action? onAction)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(BorderlessWindow.Icon(content.Kind == HudKind.Code ? "\uE8C8" : "\uE8A7", 13, GnToken.OnBtn, _theme));
        row.Children.Add(BorderlessWindow.Text(text, GnFont.Control, GnToken.OnBtn, _theme, semibold: true));
        var button = new Button
        {
            Height = 30,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = new CornerRadius(GnRadius.Control),
            Background = BorderlessWindow.Brush(GnToken.Btn, _theme),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Content = row,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, text);
        button.Click += (_, _) => onAction?.Invoke();
        return button;
    }
}
