using System.ComponentModel;
using GNative.Desktop.Design;
using GNative.Desktop.Mail;
using GNative.Desktop.ViewModels;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace GNative.App.Controls;

/// <summary>The icon buttons that show on a row while the pointer is over it.</summary>
public enum QuickAction
{
    Archive,
    Trash,
    ToggleRead,
}

/// <summary>The hover button that was clicked and the row it belongs to.</summary>
public sealed class QuickActionEventArgs(QuickAction action, ThreadRowViewModel row) : EventArgs
{
    public QuickAction Action { get; } = action;

    public ThreadRowViewModel Row { get; } = row;
}

/// <summary>
/// One list row, 60 high with a 54 high card (3 above and below, 8 at the sides, radius 9). States: read, unread, hover, selected
/// (card plus a fade of the account colour), pinned, starred, sign-in code, snoozed, scheduled and draft.
/// </summary>
public sealed partial class ThreadRowControl : ThemedControl
{
    public static readonly DependencyProperty RowProperty =
        DependencyProperty.Register(nameof(Row), typeof(ThreadRowViewModel), typeof(ThreadRowControl), new PropertyMetadata(null, OnRowChanged));

    public static readonly DependencyProperty SelectModeProperty =
        DependencyProperty.Register(nameof(SelectMode), typeof(bool), typeof(ThreadRowControl), new PropertyMetadata(false, Redraw));

    private static readonly FontFamily Mono = new(GnFont.MonoFamily);
    private static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private bool _hover;
    private bool _subscribed;
    private ThreadRowViewModel? _bound;

    // The visual tree is built once (on first render); hover, selection, theme and Row changes only update properties, so the
    // element under the pointer is never replaced (a replaced element would swallow the click) and recycled rows are cheap.
    private Grid? _root;
    private Border? _cardLayer;
    private Border? _fadeLayer;
    private GradientStop? _fadeStart;
    private GradientStop? _fadeEnd;
    private SenderAvatarControl? _avatar;
    private Border? _draftBadge;
    private TextBlock? _draftText;
    private TextBlock? _sender;
    private TextBlock? _count;
    private FontIcon? _pin;
    private FontIcon? _clip;
    private FontIcon? _snoozed;
    private FontIcon? _scheduled;
    private TextBlock? _time;
    private FontIcon? _star;
    private Run? _subject;
    private Run? _snippet;
    private Border? _codePill;
    private TextBlock? _codeText;
    private Border? _check;
    private FontIcon? _checkIcon;
    private Border? _actions;
    private Button? _readButton;
    private FontIcon? _readIcon;
    private readonly List<FontIcon> _actionIcons = [];

    public ThreadRowControl()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        PointerEntered += (_, _) => SetHover(true);
        PointerExited += (_, _) => SetHover(false);
        PointerCanceled += (_, _) => SetHover(false);
        Loaded += (_, _) => Subscribe();
        Unloaded += (_, _) =>
        {
            Unsubscribe();
            _hover = false;
        };
    }

    /// <summary>A hover button was clicked; it acts on this row only and leaves the selection alone.</summary>
    public event EventHandler<QuickActionEventArgs>? QuickActionRequested;

    public ThreadRowViewModel? Row
    {
        get => (ThreadRowViewModel?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    /// <summary>Select mode of the list (SW-92): the avatar gives way to a check circle, filled with the account colour when the row is chosen.</summary>
    public bool SelectMode
    {
        get => (bool)GetValue(SelectModeProperty);
        set => SetValue(SelectModeProperty, value);
    }

    private static void OnRowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (ThreadRowControl)d;
        control.Unsubscribe();
        if (control.IsLoaded)
        {
            control.Subscribe();
        }

        control.Render();
    }

    // A row listens to its view model only while it is in the tree: an unloaded or recycled row holds no subscription.
    private void Subscribe()
    {
        if (!_subscribed && Row is { } row)
        {
            row.PropertyChanged += OnRowPropertyChanged;
            _bound = row;
            _subscribed = true;
        }
    }

    private void Unsubscribe()
    {
        if (_subscribed && _bound is { } row)
        {
            row.PropertyChanged -= OnRowPropertyChanged;
        }

        _bound = null;
        _subscribed = false;
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ThreadRowViewModel.IsSelected) or nameof(ThreadRowViewModel.IsChecked) or nameof(ThreadRowViewModel.Row)
            or nameof(ThreadRowViewModel.TimeText) or nameof(ThreadRowViewModel.TimeIcon))
        {
            if (e.PropertyName == nameof(ThreadRowViewModel.Row))
            {
                RefreshContainerName();
            }

            Render();
        }
    }

    /// <summary>The list item's accessible name is set once, when the item is realized; an in-place update refreshes it here.</summary>
    private void RefreshContainerName()
    {
        DependencyObject? parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(this);
        while (parent is not null and not ListViewItem)
        {
            parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(parent);
        }

        if (parent is ListViewItem container && Row is { } vm)
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(container, vm.AutomationName);
        }
    }

    private void SetHover(bool value)
    {
        if (_hover != value)
        {
            _hover = value;
            Render();
        }
    }

    private void RaiseQuick(QuickAction action)
    {
        if (Row is { } row)
        {
            QuickActionRequested?.Invoke(this, new QuickActionEventArgs(action, row));
        }
    }

    protected override void Render()
    {
        if (Row is not { } vm)
        {
            return;
        }

        if (_root is null)
        {
            Build();
        }

        var row = vm.Row;
        var selected = vm.IsSelected || vm.IsChecked;
        var cardToken = selected ? GnToken.BgRaised : _hover ? GnToken.BgHover : GnToken.BgSurface;
        var unread = row.IsUnread;
        var tint = Tint(vm.TintKey);

        // Layers, bottom to top: the card colour, the fade of the account colour (selected: 16% at the left, nothing at 60%), the content.
        _cardLayer!.Visibility = selected || _hover ? Visibility.Visible : Visibility.Collapsed;
        _cardLayer.Background = Token(cardToken);
        _fadeLayer!.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        if (selected)
        {
            _fadeStart!.Color = Theming.ThemeResources.WithAlpha(tint.Color, 0.16);
            _fadeEnd!.Color = Theming.ThemeResources.WithAlpha(tint.Color, 0);
        }

        var selectMode = SelectMode;
        _avatar!.Visibility = selectMode ? Visibility.Collapsed : Visibility.Visible;
        _check!.Visibility = selectMode ? Visibility.Visible : Visibility.Collapsed;
        _check.Background = vm.IsChecked ? tint : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _check.BorderBrush = vm.IsChecked ? tint : Token(GnToken.Text3);
        _checkIcon!.Visibility = vm.IsChecked ? Visibility.Visible : Visibility.Collapsed;
        _checkIcon.Foreground = Token(GnToken.OnAcc);
        _avatar.TintKey = vm.TintKey;
        _avatar.Initials = row.Initials;
        _avatar.GapToken = cardToken;
        _avatar.State = row.IsDraft ? AvatarState.Draft : unread ? AvatarState.Unread : row.IsAutomatic ? AvatarState.Automatic : AvatarState.Read;

        _draftBadge!.Visibility = row.IsDraft ? Visibility.Visible : Visibility.Collapsed;
        _draftBadge.BorderBrush = tint;
        _draftText!.Foreground = tint;
        _sender!.Text = row.SenderName;
        _sender.FontWeight = unread ? FontWeights.Bold : FontWeights.Medium;
        _sender.Foreground = Token(GnToken.Text);
        _count!.Visibility = row.MessageCount > 1 ? Visibility.Visible : Visibility.Collapsed;
        _count.Text = row.MessageCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _count.Foreground = Token(GnToken.Text3);

        Show(_pin!, row.IsPinned, GnToken.Text3);
        Show(_clip!, row.HasAttachment, GnToken.Text3);
        Show(_snoozed!, vm.TimeIcon == TimeIcon.Snoozed, GnToken.Text3);
        Show(_scheduled!, vm.TimeIcon == TimeIcon.Scheduled, GnToken.Text3);
        _time!.Text = vm.TimeText;
        _time.FontWeight = unread ? FontWeights.SemiBold : FontWeights.Normal;
        _time.Foreground = Token(unread ? GnToken.Text : GnToken.Text3);
        Show(_star!, row.IsStarred, GnToken.AccA);

        _subject!.Text = row.Subject;
        _subject.FontWeight = unread ? FontWeights.Bold : FontWeights.Medium;
        _subject.Foreground = Token(GnToken.Text);
        _snippet!.Text = row.Snippet.Length > 0 ? "  " + row.Snippet : string.Empty;
        _snippet.Foreground = Token(GnToken.Text3);

        _codePill!.Visibility = row.Code is null ? Visibility.Collapsed : Visibility.Visible;
        _codePill.Background = Token(GnToken.BgInset);
        _codePill.BorderBrush = Token(GnToken.Border);
        _codeText!.Text = row.Code ?? string.Empty;
        _codeText.Foreground = Token(GnToken.Text);

        // The hover buttons replace the time and the flags (Mac: QuickActions); only their visibility changes while the pointer moves.
        _actions!.Visibility = _hover ? Visibility.Visible : Visibility.Collapsed;
        _actions.Background = Token(cardToken);
        _readIcon!.Glyph = unread ? "\uE8C3" : "\uE715";
        var readLabel = unread ? "Mark as read" : "Mark as unread";
        ToolTipService.SetToolTip(_readButton!, readLabel);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_readButton!, readLabel);
        foreach (var icon in _actionIcons)
        {
            icon.Foreground = Token(GnToken.Text);
        }
    }

    private void Show(FontIcon icon, bool visible, GnToken foreground)
    {
        icon.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        icon.Foreground = Token(foreground);
    }

    private void Build()
    {
        // The card: 54 high inside the 60 high row (3 above and below, 8 at the sides).
        var card = new Grid
        {
            Margin = new Thickness(8, 3, 8, 3),
            CornerRadius = new CornerRadius(GnRadius.Row),
            ColumnSpacing = 12,
            Padding = new Thickness(10, 0, 12, 0),
        };
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _avatar = new SenderAvatarControl { VerticalAlignment = VerticalAlignment.Center };
        card.Children.Add(_avatar);

        // Select mode: the check circle takes the avatar's place.
        _checkIcon = Icon("\uE73E", 13);
        _checkIcon.HorizontalAlignment = HorizontalAlignment.Center;
        _check = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            BorderThickness = new Thickness(1.5),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Child = _checkIcon,
        };
        var checkCell = new Grid { Width = GnSize.SenderAvatar, Height = GnSize.SenderAvatar, VerticalAlignment = VerticalAlignment.Center };
        checkCell.Children.Add(_check);
        card.Children.Add(checkCell);

        var lines = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(lines, 1);
        lines.Children.Add(BuildFirstLine());
        lines.Children.Add(BuildSecondLine());
        card.Children.Add(lines);

        _cardLayer = CardLayer();
        _fadeStart = new GradientStop { Offset = 0 };
        _fadeEnd = new GradientStop { Offset = 0.6 };
        _fadeLayer = CardLayer();
        _fadeLayer.Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0.5),
            EndPoint = new Windows.Foundation.Point(1, 0.5),
            GradientStops = { _fadeStart, _fadeEnd },
        };

        _root = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        _root.Children.Add(_cardLayer);
        _root.Children.Add(_fadeLayer);
        _root.Children.Add(card);
        _root.Children.Add(BuildActions());
        Content = _root;
    }

    private Border BuildActions()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        panel.Children.Add(ActionButton("\uE7B8", "Archive", QuickAction.Archive, out _));
        panel.Children.Add(ActionButton("\uE74D", "Move to Trash", QuickAction.Trash, out _));
        _readButton = ActionButton("\uE715", "Mark as unread", QuickAction.ToggleRead, out _readIcon);
        panel.Children.Add(_readButton);
        _actions = new Border
        {
            Child = panel,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(2, 0, 2, 0),
            Margin = new Thickness(0, 6, 14, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
        };
        return _actions;
    }

    private Button ActionButton(string glyph, string label, QuickAction action, out FontIcon icon)
    {
        icon = Icon(glyph, 12);
        _actionIcons.Add(icon);
        var button = new Button
        {
            Width = 24,
            Height = 24,
            Style = (Style)Application.Current.Resources["GnRowButtonStyle"],
            Content = icon,
        };
        ToolTipService.SetToolTip(button, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        button.Click += (_, _) => RaiseQuick(action);
        return button;
    }

    private static Border CardLayer() => new()
    {
        Margin = new Thickness(8, 3, 8, 3),
        CornerRadius = new CornerRadius(GnRadius.Row),
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    private Grid BuildFirstLine()
    {
        var panel = new Grid { Height = 20, ColumnSpacing = 8 };
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        _draftText = new TextBlock { Text = "Draft", FontSize = GnFont.Hint, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
        _draftBadge = new Border
        {
            Height = 17,
            Padding = new Thickness(5, 0, 5, 0),
            CornerRadius = new CornerRadius(GnRadius.Chip),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _draftText,
        };
        left.Children.Add(_draftBadge);
        _sender = new TextBlock { FontSize = GnFont.Sender, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(_sender);
        _count = new TextBlock { FontSize = GnFont.Hint, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(_count);
        panel.Children.Add(left);

        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(meta, 1);
        _pin = Icon("\uE718", 10);
        _clip = Icon("\uE16C", 11);
        _snoozed = Icon("\uE121", 10);
        _scheduled = Icon("\uE917", 10);
        _time = new TextBlock { FontFamily = Mono, FontSize = GnFont.Mono, VerticalAlignment = VerticalAlignment.Center };
        _star = Icon("\uE735", 11);
        foreach (var element in new UIElement[] { _pin, _clip, _snoozed, _scheduled, _time, _star })
        {
            meta.Children.Add(element);
        }

        panel.Children.Add(meta);
        return panel;
    }

    private Grid BuildSecondLine()
    {
        var line = new Grid { Height = 20, ColumnSpacing = 8 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
        _subject = new Run { FontSize = GnFont.Sender };
        _snippet = new Run { FontSize = GnFont.Control, FontWeight = FontWeights.Normal };
        text.Inlines.Add(_subject);
        text.Inlines.Add(_snippet);
        line.Children.Add(text);

        _codeText = new TextBlock { FontFamily = Mono, FontSize = GnFont.Mono, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _codePill = new Border
        {
            Height = 22,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _codeText,
        };
        Grid.SetColumn(_codePill, 1);
        line.Children.Add(_codePill);
        return line;
    }

    private static FontIcon Icon(string glyph, double size) => new()
    {
        Glyph = glyph,
        FontSize = size,
        FontFamily = Icons,
        VerticalAlignment = VerticalAlignment.Center,
    };
}
