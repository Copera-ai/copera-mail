using GNative.Desktop.Design;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace GNative.App.Controls;

/// <summary>What the bulk bar of the list header asks for.</summary>
public enum BulkCommand
{
    SelectAll,
    Cancel,
    MarkRead,
    MarkUnread,
    Archive,
    Trash,
    Label,
    MoveTo,
}

/// <summary>A bulk bar command and the button it came from (the label and move flyouts open under it).</summary>
public sealed class BulkCommandEventArgs(BulkCommand command, FrameworkElement source) : EventArgs
{
    public BulkCommand Command { get; } = command;

    public FrameworkElement Source { get; } = source;
}

/// <summary>
/// The list header while two or more conversations are chosen (SW-92, the Mac's bulk toolbar): "N selected", a select-all box and
/// Cancel on the first line; Mark as read / Mark as unread (whichever applies), Archive, Move to Trash, Label… and Move to… as icon
/// over label on the second. It only reports the command; the window runs it.
/// </summary>
public sealed partial class BulkBarControl : ThemedControl
{
    private static readonly Microsoft.UI.Xaml.Media.FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly Grid _root = new() { MinHeight = 52 };
    private readonly CheckBox _all = new() { IsThreeState = true, MinWidth = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _count = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _cancelPill = new() { Height = 28, Padding = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(GnRadius.Row), BorderThickness = new Thickness(1) };
    private readonly TextBlock _cancelText = new() { Text = "Cancel", FontSize = 13, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _actions = new() { Margin = new Thickness(8, 0, 8, 8) };
    private readonly Dictionary<BulkCommand, Button> _buttons = [];
    private readonly List<(FontIcon Icon, TextBlock Label)> _visuals = [];
    private bool _read = true;
    private bool _unread = true;
    private bool _syncing;

    public BulkBarControl()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new Grid { Padding = new Thickness(16, 0, 16, 0), ColumnSpacing = 10 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AutomationProperties.SetName(_all, "Select all conversations");
        ToolTipService.SetToolTip(_all, "Select all");
        _all.Click += (_, _) =>
        {
            if (!_syncing)
            {
                CommandRequested?.Invoke(this, new BulkCommandEventArgs(BulkCommand.SelectAll, _all));
            }
        };
        top.Children.Add(_all);
        Grid.SetColumn(_count, 1);
        top.Children.Add(_count);

        _cancelPill.Child = _cancelText;
        var cancel = new Button
        {
            Style = (Style)Application.Current.Resources["GnRowButtonStyle"],
            Content = _cancelPill,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(cancel, "Cancel");
        ToolTipService.SetToolTip(cancel, "Cancel (Esc)");
        cancel.Click += (_, _) => CommandRequested?.Invoke(this, new BulkCommandEventArgs(BulkCommand.Cancel, cancel));
        Grid.SetColumn(cancel, 2);
        top.Children.Add(cancel);
        _root.Children.Add(top);

        Grid.SetRow(_actions, 1);
        _root.Children.Add(_actions);
        Make(BulkCommand.MarkRead, "\uE8C3", "Mark as read");
        Make(BulkCommand.MarkUnread, "\uE715", "Mark as unread");
        Make(BulkCommand.Archive, "\uE7B8", "Archive");
        Make(BulkCommand.Trash, "\uE74D", "Move to Trash");
        Make(BulkCommand.Label, "\uE8EC", "Label…");
        Make(BulkCommand.MoveTo, "\uE8B7", "Move to…");
        Layout();
        Content = _root;
        AutomationProperties.SetName(this, "Bulk actions");
    }

    /// <summary>A bar command was clicked.</summary>
    public event EventHandler<BulkCommandEventArgs>? CommandRequested;

    /// <summary>Shows the count, the state of the select-all box and which of read / unread apply.</summary>
    public void Update(string countText, bool? allState, bool showsRead, bool showsUnread)
    {
        _count.Text = countText;
        _syncing = true;
        _all.IsChecked = allState;
        _syncing = false;
        if (showsRead != _read || showsUnread != _unread)
        {
            _read = showsRead;
            _unread = showsUnread;
            Layout();
        }
    }

    private void Make(BulkCommand command, string glyph, string label)
    {
        var icon = new FontIcon { Glyph = glyph, FontFamily = Icons, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center };
        var text = new TextBlock
        {
            Text = label,
            FontSize = 11,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var stack = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(icon);
        stack.Children.Add(text);
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["GnRowButtonStyle"],
            Content = stack,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            MinHeight = 48,
            Padding = new Thickness(2, 4, 2, 4),
        };
        AutomationProperties.SetName(button, label.TrimEnd('…'));
        ToolTipService.SetToolTip(button, label.TrimEnd('…'));
        button.Click += (_, _) => CommandRequested?.Invoke(this, new BulkCommandEventArgs(command, button));
        _buttons[command] = button;
        _visuals.Add((icon, text));
    }

    /// <summary>One equal column per visible button: read and unread each only when they apply.</summary>
    private void Layout()
    {
        _actions.Children.Clear();
        _actions.ColumnDefinitions.Clear();
        var order = new List<BulkCommand>();
        if (_read)
        {
            order.Add(BulkCommand.MarkRead);
        }

        if (_unread)
        {
            order.Add(BulkCommand.MarkUnread);
        }

        order.AddRange([BulkCommand.Archive, BulkCommand.Trash, BulkCommand.Label, BulkCommand.MoveTo]);
        for (var at = 0; at < order.Count; at++)
        {
            _actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_buttons[order[at]], at);
            _actions.Children.Add(_buttons[order[at]]);
        }
    }

    protected override void Render()
    {
        _root.Background = Token(GnToken.BgSurface);
        _count.Foreground = Token(GnToken.Text);
        _cancelPill.BorderBrush = Token(GnToken.Border);
        _cancelText.Foreground = Token(GnToken.Text);
        foreach (var (icon, label) in _visuals)
        {
            icon.Foreground = Token(GnToken.Text2);
            label.Foreground = Token(GnToken.Text);
        }
    }
}
