using GNative.Desktop.Design;
using GNative.Desktop.Services;
using GNative.Desktop.ViewModels;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace GNative.App.Controls;

/// <summary>
/// The reader area while two or more conversations are chosen (ReaderPlaceholderView.swift, "N Conversations Selected"): a title, a line and the
/// four bulk actions, Archive, Move to Trash, Mark as read and Mark as unread. It only reports the action; the window runs it.
/// </summary>
public sealed partial class BulkSelectionControl : ThemedControl
{
    private static readonly Microsoft.UI.Xaml.Media.FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly TextBlock _title = new() { FontSize = 20, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _message = new() { FontSize = 13, Text = MainWindowViewModel.BulkMessage, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _hint = new() { FontSize = 12, Text = MainWindowViewModel.BulkHint, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly List<(Border Pill, FontIcon Icon, TextBlock Label)> _buttons = [];
    private readonly Grid _root = new();

    public BulkSelectionControl()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        // Two by two: the reader column can be as narrow as 420 px.
        var row = new Grid { ColumnSpacing = 10, RowSpacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Place(row, Pill("\uE7B8", "Archive", ThreadAction.Archive), 0, 0);
        Place(row, Pill("\uE74D", "Move to Trash", ThreadAction.Trash), 0, 1);
        Place(row, Pill("\uE8C3", "Mark as read", ThreadAction.MarkRead), 1, 0);
        Place(row, Pill("\uE715", "Mark as unread", ThreadAction.MarkUnread), 1, 1);
        var stack = new StackPanel { Spacing = 18, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(_title);
        stack.Children.Add(_message);
        stack.Children.Add(row);
        stack.Children.Add(_hint);
        _root.Children.Add(stack);
        Content = _root;
        AutomationProperties.SetName(this, "Selected conversations");
    }

    /// <summary>A bulk button was clicked.</summary>
    public event EventHandler<ThreadAction>? ActionRequested;

    public string Title
    {
        get => _title.Text;
        set
        {
            _title.Text = value;
            AutomationProperties.SetName(this, value);
        }
    }

    private static void Place(Grid grid, Button button, int row, int column)
    {
        Grid.SetRow(button, row);
        Grid.SetColumn(button, column);
        grid.Children.Add(button);
    }

    private Button Pill(string glyph, string label, ThreadAction action)
    {
        var icon = new FontIcon { Glyph = glyph, FontFamily = Icons, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(icon);
        content.Children.Add(text);
        var pill = new Border
        {
            Child = content,
            Height = 34,
            Padding = new Thickness(14, 0, 14, 0),
            CornerRadius = new CornerRadius(GnRadius.Row),
            BorderThickness = new Thickness(1),
        };
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["GnRowButtonStyle"],
            Content = pill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        button.Click += (_, _) => ActionRequested?.Invoke(this, action);
        _buttons.Add((pill, icon, text));
        return button;
    }

    protected override void Render()
    {
        _root.Background = Token(GnToken.BgSurface);
        _title.Foreground = Token(GnToken.Text);
        _message.Foreground = Token(GnToken.Text2);
        _hint.Foreground = Token(GnToken.Text3);
        foreach (var (pill, icon, label) in _buttons)
        {
            pill.BorderBrush = Token(GnToken.Border);
            icon.Foreground = Token(GnToken.Text2);
            label.Foreground = Token(GnToken.Text);
        }
    }
}
