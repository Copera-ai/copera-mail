using GNative.App.Theming;
using GNative.Desktop.Design;
using GNative.Desktop.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace GNative.App.Shell;

/// <summary>
/// The menu of the tray icon (MenuBarContent.swift): a 252 wide card with the unread total, a row per account, the codes of the last
/// 15 minutes and the app's commands. Drawn by the app, not by Windows' menu, so it carries the account colours. It opens at the icon
/// and closes the moment it loses the focus, like any menu.
/// </summary>
internal sealed class TrayMenuWindow
{
    public const double Width = 252;
    private const double Padding = 6;
    private const double TitleHeight = 30;
    private const double SeparatorHeight = 9;

    private readonly Window _window = new() { Title = "Copera Mail" };
    private readonly nint _hwnd;
    private readonly ElementTheme _theme;
    private Action<TrayEntry>? _onPick;

    public TrayMenuWindow(ElementTheme theme)
    {
        _theme = theme;
        _hwnd = BorderlessWindow.Configure(_window, takesFocus: true);
        _window.Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                Hide();
            }
        };
    }

    public bool IsOpen { get; private set; }

    /// <summary>Opens the menu next to the icon at (<paramref name="x"/>, <paramref name="y"/>), in screen pixels.</summary>
    public void Show(IReadOnlyList<TrayEntry> entries, int x, int y, Action<TrayEntry> onPick)
    {
        _onPick = onPick;
        var height = Padding * 2 + entries.Sum(HeightOf);
        _window.Content = Build(entries, height);
        var (scale, area) = BorderlessWindow.PlaceOnMonitorOf(_window, _hwnd, new PointInt32(x, y), Width, height);
        var pixelWidth = (int)Math.Round(Width * scale);
        var pixelHeight = (int)Math.Round(height * scale);
        var margin = (int)Math.Round(8 * scale);
        var left = Math.Clamp(x - (pixelWidth / 2), area.X + margin, Math.Max(area.X + margin, area.X + area.Width - pixelWidth - margin));
        // Above the icon when it sits in the lower half (the usual taskbar), below it otherwise.
        var top = y > area.Y + (area.Height / 2) ? y - pixelHeight - margin : y + margin;
        top = Math.Clamp(top, area.Y + margin, Math.Max(area.Y + margin, area.Y + area.Height - pixelHeight - margin));
        _window.AppWindow.Move(new PointInt32(left, top));
        _window.AppWindow.Show(true);
        BorderlessWindow.StripFrame(_hwnd);
        _window.Activate();
        IsOpen = true;
    }

    public void Hide()
    {
        if (!IsOpen)
        {
            return;
        }

        IsOpen = false;
        _window.AppWindow.Hide();
    }

    public void Close() => _window.Close();

    private static double HeightOf(TrayEntry entry) => entry switch
    {
        TrayTitle => TitleHeight,
        TraySeparator => SeparatorHeight,
        _ => GnSize.MenuItem,
    };

    private Border Build(IReadOnlyList<TrayEntry> entries, double height)
    {
        var stack = new StackPanel { Padding = new Thickness(Padding) };
        foreach (var entry in entries)
        {
            stack.Children.Add(entry switch
            {
                TrayTitle title => Title(title.Text),
                TraySeparator => BorderlessWindow.Separator(_theme),
                TrayHeader header => Header(header.Text),
                TrayAccountRow account => Row(AccountContent(account), entry, account.AutomationName),
                TrayCodeRow code => Row(CodeContent(code), entry, code.Primary + ", " + code.Secondary),
                TrayCommandRow command => Row(BorderlessWindow.Text(command.Title, GnFont.Control, GnToken.Text, _theme), entry, command.Title),
                _ => throw new InvalidOperationException("Unknown tray entry."),
            });
        }

        var card = BorderlessWindow.Card(stack, _theme);
        card.Width = Width;
        card.Height = height;
        return card;
    }

    private Grid Title(string text)
    {
        var block = BorderlessWindow.Text(text, GnFont.Title, GnToken.Text, _theme, semibold: true);
        block.Margin = new Thickness(8, 0, 8, 0);
        var holder = new Grid { Height = TitleHeight };
        holder.Children.Add(block);
        return holder;
    }

    private Grid Header(string text)
    {
        var block = BorderlessWindow.Text(text, GnFont.Control, GnToken.Text3, _theme);
        block.Margin = new Thickness(8, 0, 8, 0);
        var holder = new Grid { Height = GnSize.MenuItem };
        holder.Children.Add(block);
        return holder;
    }

    private Button Row(UIElement content, TrayEntry entry, string name)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["GnRowButtonStyle"],
            Height = GnSize.MenuItem,
            Padding = new Thickness(8, 0, 8, 0),
            Content = content,
        };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) =>
        {
            Hide();
            _onPick?.Invoke(entry);
        };
        return button;
    }

    private Grid AccountContent(TrayAccountRow account)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center };
        dot.Fill = TintBrush(account.TintKey);
        grid.Children.Add(dot);
        var name = BorderlessWindow.Text(account.Name, GnFont.Control, GnToken.Text, _theme);
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        var unread = BorderlessWindow.Text(account.Unread.ToString(System.Globalization.CultureInfo.InvariantCulture), GnFont.Mono, GnToken.Text3, _theme, mono: true);
        Grid.SetColumn(unread, 2);
        grid.Children.Add(unread);
        return grid;
    }

    private Grid CodeContent(TrayCodeRow code)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var primary = code.Arrival.DisplayCode is not null
            ? BorderlessWindow.Text(code.Primary, 13, GnToken.Text, _theme, mono: true, semibold: true)
            : BorderlessWindow.Text(code.Primary, GnFont.Control, GnToken.Text, _theme);
        grid.Children.Add(primary);
        var secondary = BorderlessWindow.Text(code.Secondary, GnFont.Hint, GnToken.Text3, _theme);
        secondary.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(secondary, 1);
        grid.Children.Add(secondary);
        return grid;
    }

    private Brush TintBrush(string key) =>
        key.Length == 0 ? BorderlessWindow.Brush(GnToken.Text3, _theme) : ThemeResources.Brush(key, _theme);
}
