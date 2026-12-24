using GNative.App.Theming;
using GNative.Desktop.Design;
using GNative.Desktop.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace GNative.App.Shell;

/// <summary>
/// Ctrl+Shift+O (GoToFolderPanel.swift): a 340 wide panel to type a folder name and jump to it, across accounts. It sits over the
/// main window; Escape, a click outside or picking a folder closes it. The logic is in <see cref="GoToFolderModel"/>.
/// </summary>
internal sealed class GoToFolderPanel : Grid
{
    private readonly TextBox _query = new() { PlaceholderText = "Go to Folder", Height = 34 };
    private readonly StackPanel _rows = new();
    private readonly Func<ElementTheme> _theme;
    private readonly Func<string, ElementTheme, Microsoft.UI.Xaml.Media.Brush> _tint;
    private GoToFolderModel? _model;

    public GoToFolderPanel(Func<ElementTheme> theme)
    {
        _theme = theme;
        _tint = (key, current) => ThemeResources.Brush(key, current);
        Visibility = Visibility.Collapsed;
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Tapped += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, this))
            {
                Close();
            }
        };
        _query.TextChanged += (_, _) =>
        {
            if (_model is not null)
            {
                _model.Query = _query.Text;
                Render();
            }
        };
        _query.PreviewKeyDown += OnKeyDown;
        AutomationProperties.SetName(_query, "Go to Folder");
    }

    public event Action<FolderChoice>? Chosen;

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Open(IReadOnlyList<FolderChoice> choices)
    {
        _model = new GoToFolderModel(choices);
        _query.Text = string.Empty;
        Children.Clear();
        Children.Add(BuildCard());
        Render();
        Visibility = Visibility.Visible;
        _ = _query.Focus(FocusState.Programmatic);
    }

    public void Close()
    {
        Visibility = Visibility.Collapsed;
        _model = null;
    }

    private Microsoft.UI.Xaml.Controls.Border BuildCard()
    {
        var theme = _theme();
        _query.Background = ThemeResources.Brush(GnToken.BgInset, theme);
        _query.CornerRadius = new CornerRadius(GnRadius.Field);
        var scroll = new ScrollViewer { MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _rows };
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(_query);
        stack.Children.Add(scroll);
        return new Microsoft.UI.Xaml.Controls.Border
        {
            Width = 340,
            Margin = new Thickness(0, 140, 0, 0),
            Padding = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(GnRadius.Sheet),
            Background = ThemeResources.Brush(GnToken.BgRaised, theme),
            BorderBrush = ThemeResources.Brush(GnToken.Border, theme),
            BorderThickness = new Thickness(1),
            Child = stack,
        };
    }

    private void Render()
    {
        if (_model is null)
        {
            return;
        }

        var theme = _theme();
        _rows.Children.Clear();
        for (var index = 0; index < _model.Results.Count; index++)
        {
            _rows.Children.Add(Row(_model.Results[index], index == _model.Highlighted, theme));
        }

        if (_model.Results.Count == 0)
        {
            var none = BorderlessWindow.Text("No folders", GnFont.Control, GnToken.Text3, theme);
            none.Margin = new Thickness(12);
            _rows.Children.Add(none);
        }
    }

    private Microsoft.UI.Xaml.Controls.Button Row(FolderChoice choice, bool selected, ElementTheme theme)
    {
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(8, 0, 8, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = BorderlessWindow.Icon(GlyphOf(choice.Glyph), 13, GnToken.Text2, theme);
        grid.Children.Add(icon);
        var title = BorderlessWindow.Text(choice.Title, GnFont.Control, GnToken.Text, theme);
        Grid.SetColumn(title, 1);
        grid.Children.Add(title);
        if (choice.Account is { } account && choice.TintKey is { } key)
        {
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = _tint(key, theme), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(dot, 2);
            grid.Children.Add(dot);
            var name = BorderlessWindow.Text(account.Name, GnFont.Hint, GnToken.Text3, theme);
            Grid.SetColumn(name, 3);
            grid.Children.Add(name);
        }

        var holder = new Microsoft.UI.Xaml.Controls.Border
        {
            CornerRadius = new CornerRadius(GnRadius.MenuItem),
            Background = selected ? ThemeResources.Brush(GnToken.BgHover, theme) : null,
            Child = grid,
        };
        var button = new Microsoft.UI.Xaml.Controls.Button
        {
            Style = (Style)Application.Current.Resources["GnPlainButtonStyle"],
            Height = GnSize.MenuItem,
            Content = holder,
        };
        AutomationProperties.SetName(button, choice.Account is null ? choice.Title : choice.Title + ", " + choice.Account.Name);
        button.Click += (_, _) => Choose(choice);
        return button;
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_model is null)
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Down:
                _model.MoveDown();
                Render();
                e.Handled = true;
                break;
            case VirtualKey.Up:
                _model.MoveUp();
                Render();
                e.Handled = true;
                break;
            case VirtualKey.Enter:
                if (_model.HighlightedChoice is { } choice)
                {
                    Choose(choice);
                }

                e.Handled = true;
                break;
            case VirtualKey.Escape:
                Close();
                e.Handled = true;
                break;
            default:
                break;
        }
    }

    private void Choose(FolderChoice choice)
    {
        Close();
        Chosen?.Invoke(choice);
    }

    private static string GlyphOf(FolderGlyph glyph) => glyph switch
    {
        FolderGlyph.Inbox => "\uE715",
        FolderGlyph.Starred => "\uE734",
        FolderGlyph.Snoozed => "\uE121",
        FolderGlyph.Sent => "\uE724",
        FolderGlyph.Drafts => "\uE70F",
        FolderGlyph.AllMail => "\uE8F1",
        FolderGlyph.Spam => "\uE730",
        FolderGlyph.Trash => "\uE74D",
        _ => "\uE8EC",
    };
}
