using GNative.Desktop.Design;
using GNative.Desktop.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace GNative.App.Settings;

/// <summary>
/// A pane of Settings, built in code from the same parts as the Mac's panes (cards, rows, popups, previews). A pane reads and writes
/// only through the <see cref="SettingsModel"/>; it keeps no state of its own that the model could hold.
/// </summary>
internal abstract class PaneBase
{
    private readonly ThemeBinder _root;

    protected PaneBase(PaneContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Model = context.Model;
        Host = context.Host;
        _root = context.Binder.Child();
        T = _root;
    }

    protected SettingsModel Model { get; }

    protected IPaneHost Host { get; }

    /// <summary>The binder of what is being built now (a rebuilt region has its own, detached on the next rebuild).</summary>
    protected ThemeBinder T { get; private set; }

    public abstract UIElement Build();

    /// <summary>Called when the pane is replaced: its colour hooks go away with it.</summary>
    public virtual void Close() => _root.Detach();

    // Text and icons

    protected TextBlock Text(string text, GnToken token = GnToken.Text, double size = GnFont.Control, Windows.UI.Text.FontWeight? weight = null, bool wrap = false, bool mono = false)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            Foreground = T.Brush(token),
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (mono)
        {
            block.FontFamily = new FontFamily(GnFont.MonoFamily);
        }

        return block;
    }

    protected TextBlock Hint(string text) => Text(text, GnToken.Text3, GnFont.Hint, wrap: true);

    protected FontIcon Icon(string glyph, double size = 14, GnToken token = GnToken.Text2) => new()
    {
        Glyph = glyph,
        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        FontSize = size,
        Foreground = T.Brush(token),
        VerticalAlignment = VerticalAlignment.Center,
    };

    // Layout

    protected static StackPanel Column(double spacing, params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = spacing };
        foreach (var child in children)
        {
            panel.Children.Add(child);
        }

        return panel;
    }

    protected static StackPanel RowOf(double spacing, params UIElement[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in children)
        {
            panel.Children.Add(child);
        }

        return panel;
    }

    /// <summary>Groups of a pane, one under the other (the Mac's xl spacing).</summary>
    protected static StackPanel Stack(params UIElement[] children) => Column(GnSpacing.Xl, children);

    /// <summary>A header, then a card (or anything) under it, and an optional footnote.</summary>
    protected StackPanel Group(string? title, UIElement content, string? footnote = null)
    {
        var panel = new StackPanel { Spacing = 10 };
        if (title is not null)
        {
            var header = Text(title, GnToken.Text3, GnFont.Control, FontWeights.Medium);
            header.Margin = new Thickness(2, 0, 0, 0);
            AutomationProperties.SetHeadingLevel(header, AutomationHeadingLevel.Level2);
            panel.Children.Add(header);
        }

        panel.Children.Add(content);
        if (footnote is not null)
        {
            var note = Hint(footnote);
            note.Margin = new Thickness(2, 0, 0, 0);
            panel.Children.Add(note);
        }

        return panel;
    }

    /// <summary>Two columns of groups, as the panes with a preview lay out.</summary>
    protected static Grid Columns(UIElement leading, UIElement trailing)
    {
        var grid = new Grid { ColumnSpacing = GnSpacing.Xl };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn((FrameworkElement)trailing, 1);
        grid.Children.Add(leading);
        grid.Children.Add(trailing);
        return grid;
    }

    protected Border Surface(UIElement child, GnToken background, double radius, bool edge = true, Thickness? padding = null)
    {
        var border = new Border
        {
            Child = child,
            Background = T.Brush(background),
            CornerRadius = new CornerRadius(radius),
            Padding = padding ?? new Thickness(0),
        };
        if (edge)
        {
            border.BorderBrush = T.Brush(GnToken.Border);
            border.BorderThickness = new Thickness(1);
        }

        return border;
    }

    /// <summary>Radius 12 on bg-raised, hairline dividers between rows.</summary>
    protected Border Card(params UIElement[] rows)
    {
        var panel = new StackPanel();
        for (var index = 0; index < rows.Length; index++)
        {
            if (index > 0)
            {
                panel.Children.Add(new Rectangle { Height = 1, Fill = T.Brush(GnToken.Border) });
            }

            panel.Children.Add(rows[index]);
        }

        return Surface(panel, GnToken.BgRaised, GnRadius.Card);
    }

    /// <summary>A row at least 44 high: title and optional hint on the left, control on the right.</summary>
    protected Grid Row(string title, UIElement control, string? hint = null, bool enabled = true)
    {
        var grid = new Grid { MinHeight = GnSize.SettingsRow, Padding = new Thickness(GnSpacing.L, GnSpacing.S, GnSpacing.L, GnSpacing.S), ColumnSpacing = GnSpacing.M };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Text(title, wrap: true));
        if (hint is not null)
        {
            texts.Children.Add(Hint(hint));
        }

        Grid.SetColumn((FrameworkElement)control, 1);
        ((FrameworkElement)control).VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(texts);
        grid.Children.Add(control);
        if (!enabled)
        {
            grid.Opacity = 0.4;
            if (control is Control inner)
            {
                inner.IsEnabled = false;
            }
            else
            {
                grid.IsHitTestVisible = false;
            }
        }

        return grid;
    }

    protected Grid SwitchRow(string title, bool isOn, Action<bool> set, string? hint = null, Func<AccountTint>? tint = null, bool enabled = true) =>
        Row(title, Switch(title, isOn, set, tint), hint, enabled);

    protected Grid PopupRow<TEnum>(string title, TEnum selected, Action<TEnum> set, Func<TEnum, string> label, string? hint = null)
        where TEnum : struct, Enum =>
        Row(title, Popup([.. Enum.GetValues<TEnum>().Select(value => (label(value), value))], selected, set, title), hint);

    // Controls

    /// <summary>36 by 22 switch: on in btn, or in the account colour when a tint is given.</summary>
    protected ToggleSwitch Switch(string label, bool isOn, Action<bool> set, Func<AccountTint>? tint = null)
    {
        var toggle = new ToggleSwitch
        {
            IsOn = isOn,
            OnContent = null,
            OffContent = null,
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var on = tint is null ? (Brush)T.Brush(GnToken.Btn) : T.Tint(tint);
        var knobOn = T.Brush(tint is null ? GnToken.OnBtn : GnToken.OnAcc);
        var off = T.Brush(GnToken.BgHover);
        var knobOff = T.Brush(GnToken.Text3);
        foreach (var state in new[] { string.Empty, "PointerOver", "Pressed" })
        {
            toggle.Resources["ToggleSwitchFillOn" + state] = on;
            toggle.Resources["ToggleSwitchStrokeOn" + state] = on;
            toggle.Resources["ToggleSwitchFillOff" + state] = off;
            toggle.Resources["ToggleSwitchStrokeOff" + state] = knobOff;
            toggle.Resources["ToggleSwitchKnobFillOn" + state] = knobOn;
            toggle.Resources["ToggleSwitchKnobFillOff" + state] = knobOff;
        }

        AutomationProperties.SetName(toggle, label);
        toggle.Toggled += (_, _) => set(toggle.IsOn);
        return toggle;
    }

    /// <summary>The look of every button: a rounded box on a token, a hover token and a text token.</summary>
    protected Button Styled(Button button, GnToken background, GnToken hover, GnToken foreground, GnToken? edge, double radius = GnRadius.Control)
    {
        ArgumentNullException.ThrowIfNull(button);
        var back = T.Brush(background);
        var over = T.Brush(hover);
        var fore = T.Brush(foreground);
        var border = edge is { } token ? T.Brush(token) : (Brush)new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var (state, fill) in new[] { (string.Empty, back), ("PointerOver", over), ("Pressed", over), ("Disabled", back) })
        {
            button.Resources["ButtonBackground" + state] = fill;
            button.Resources["ButtonBorderBrush" + state] = border;
            button.Resources["ButtonForeground" + state] = fore;
        }

        button.CornerRadius = new CornerRadius(radius);
        button.MinHeight = 0;
        button.MinWidth = 0;
        button.FontSize = GnFont.Control;
        return button;
    }

    protected Button SecondaryButton(string text, Action click, string? name = null)
    {
        var button = Styled(new Button { Content = text, Height = 30, Padding = new Thickness(14, 0, 14, 0), BorderThickness = new Thickness(1) }, GnToken.BgRaised, GnToken.BgHover, GnToken.Text, GnToken.Border);
        AutomationProperties.SetName(button, name ?? text);
        button.Click += (_, _) => click();
        return button;
    }

    protected Button PrimaryButton(string text, Action click, string? name = null)
    {
        var button = Styled(new Button { Content = text, Height = 30, Padding = new Thickness(16, 0, 16, 0), FontWeight = FontWeights.SemiBold }, GnToken.Btn, GnToken.Btn, GnToken.OnBtn, null);
        AutomationProperties.SetName(button, name ?? text);
        button.Click += (_, _) => click();
        return button;
    }

    protected Button DangerButton(string text, Action click)
    {
        var button = Styled(new Button { Content = text, Height = 30, Padding = new Thickness(14, 0, 14, 0), BorderThickness = new Thickness(1) }, GnToken.BgRaised, GnToken.BgHover, GnToken.Danger, GnToken.Border);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A 28 square button with a glyph.</summary>
    protected Button IconButton(string glyph, string name, Action click)
    {
        var button = Styled(new Button { Width = GnSize.IconButton, Height = GnSize.IconButton, Padding = new Thickness(0), Content = Icon(glyph, 13, GnToken.Text2) }, GnToken.BgRaised, GnToken.BgHover, GnToken.Text, null);
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A 28 px popup: the chosen title and a chevron; the menu is a system menu.</summary>
    protected Button Popup<TValue>(IReadOnlyList<(string Title, TValue Value)> options, TValue selected, Action<TValue> set, string name, double? minWidth = null)
        where TValue : notnull
    {
        var label = Text(options.FirstOrDefault(option => EqualityComparer<TValue>.Default.Equals(option.Value, selected)).Title ?? string.Empty);
        var grid = new Grid { ColumnSpacing = GnSpacing.S };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var chevron = Icon("\uE70D", 9, GnToken.Text3);
        Grid.SetColumn(chevron, 1);
        grid.Children.Add(label);
        grid.Children.Add(chevron);
        var button = Styled(
            new Button { Content = grid, Height = GnSize.Popup, Padding = new Thickness(10, 0, 10, 0), MinWidth = minWidth ?? 0, HorizontalContentAlignment = HorizontalAlignment.Stretch },
            GnToken.BgHover, GnToken.Border, GnToken.Text, null);
        AutomationProperties.SetName(button, name);
        var flyout = new MenuFlyout();
        foreach (var (title, value) in options)
        {
            var item = new RadioMenuFlyoutItem { Text = title, GroupName = name, IsChecked = EqualityComparer<TValue>.Default.Equals(value, selected) };
            item.Click += (_, _) =>
            {
                label.Text = title;
                set(value);
            };
            flyout.Items.Add(item);
        }

        button.Flyout = flyout;
        return button;
    }

    /// <summary>Segmented control: a pill track on bg-inset, the chosen segment in btn.</summary>
    protected Border Segmented<TValue>(IReadOnlyList<(string Title, TValue Value)> options, TValue selected, Action<TValue> set)
        where TValue : notnull
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        var buttons = new List<(Button Button, Border Back, TextBlock Label, TValue Value)>();

        void Paint(TValue chosen)
        {
            foreach (var (button, back, label, value) in buttons)
            {
                var isSelected = EqualityComparer<TValue>.Default.Equals(value, chosen);
                back.Background = T.Brush(isSelected ? GnToken.Btn : GnToken.BgInset);
                label.Foreground = T.Brush(isSelected ? GnToken.OnBtn : GnToken.Text2);
                AutomationProperties.SetName(button, isSelected ? label.Text + ", selected" : label.Text);
            }
        }

        foreach (var (title, value) in options)
        {
            var label = Text(title);
            // The plain button style draws no background of its own, so the pill is a border inside it.
            var back = new Border { Child = label, Height = 28, Padding = new Thickness(14, 0, 14, 0), CornerRadius = new CornerRadius(GnRadius.Control) };
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var button = new Button
            {
                Content = back,
                MinWidth = 0,
                MinHeight = 0,
                Style = (Style)Application.Current.Resources["GnPlainButtonStyle"],
            };
            buttons.Add((button, back, label, value));
            var captured = value;
            button.Click += (_, _) =>
            {
                Paint(captured);
                set(captured);
            };
            stack.Children.Add(button);
        }

        Paint(selected);
        T.Bind(_ => Paint(selected));
        return Surface(stack, GnToken.BgInset, GnRadius.Field, edge: false, padding: new Thickness(2));
    }

    /// <summary>A plain button whose content carries the selection or hover colour (the plain style has no background of its own).</summary>
    protected Button RowButton(UIElement content, bool selected, Action click, double? height = null)
    {
        var back = new Border { Child = content, Background = selected ? T.Brush(GnToken.BgHover) : null };
        if (height is { } fixedHeight)
        {
            back.Height = fixedHeight;
        }

        var button = new Button { Content = back, Style = (Style)Application.Current.Resources["GnPlainButtonStyle"] };
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Text field on bg-inset, radius 8.</summary>
    protected TextBox Field(string placeholder, string value, Action<string> changed, bool mono = false, double? width = null, bool multiline = false)
    {
        var box = new TextBox
        {
            Text = value,
            PlaceholderText = placeholder,
            FontSize = GnFont.Control,
            CornerRadius = new CornerRadius(GnRadius.Field),
            MinHeight = 30,
            Padding = new Thickness(10, 5, 10, 5),
            BorderThickness = new Thickness(1),
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        if (width is { } fixedWidth)
        {
            box.Width = fixedWidth;
        }

        if (mono)
        {
            box.FontFamily = new FontFamily(GnFont.MonoFamily);
        }

        var inset = T.Brush(GnToken.BgInset);
        foreach (var state in new[] { string.Empty, "PointerOver", "Focused" })
        {
            box.Resources["TextControlBackground" + state] = inset;
        }

        box.Resources["TextControlForeground"] = T.Brush(GnToken.Text);
        box.Resources["TextControlForegroundPointerOver"] = T.Brush(GnToken.Text);
        box.Resources["TextControlForegroundFocused"] = T.Brush(GnToken.Text);
        box.Resources["TextControlPlaceholderForeground"] = T.Brush(GnToken.Text3);
        box.Resources["TextControlPlaceholderForegroundPointerOver"] = T.Brush(GnToken.Text3);
        box.Resources["TextControlPlaceholderForegroundFocused"] = T.Brush(GnToken.Text3);
        box.Resources["TextControlBorderBrush"] = T.Brush(GnToken.Border);
        box.Resources["TextControlBorderBrushPointerOver"] = T.Brush(GnToken.Border);
        box.Resources["TextControlBorderBrushFocused"] = T.Brush(GnToken.Text3);
        AutomationProperties.SetName(box, placeholder);
        box.TextChanged += (_, _) => changed(box.Text);
        return box;
    }

    protected Slider StyledSlider(double minimum, double maximum, double step, double value, Action<double> set, string name)
    {
        var slider = new Slider { Minimum = minimum, Maximum = maximum, StepFrequency = step, Value = value, MinWidth = 120 };
        foreach (var state in new[] { string.Empty, "PointerOver", "Pressed" })
        {
            slider.Resources["SliderThumbBackground" + state] = T.Brush(GnToken.Btn);
        }

        slider.Resources["SliderTrackFill"] = T.Brush(GnToken.BgHover);
        slider.Resources["SliderTrackFillPointerOver"] = T.Brush(GnToken.BgHover);
        slider.Resources["SliderTrackValueFill"] = T.Brush(GnToken.Btn);
        slider.Resources["SliderTrackValueFillPointerOver"] = T.Brush(GnToken.Btn);
        slider.Resources["SliderTrackValueFillPressed"] = T.Brush(GnToken.Btn);
        slider.Resources["SliderTickBarFill"] = T.Brush(GnToken.Text3);
        AutomationProperties.SetName(slider, name);
        slider.ValueChanged += (_, args) => set(args.NewValue);
        return slider;
    }

    // Decoration

    /// <summary>The darker panel the previews sit in (bg-inset, radius 12).</summary>
    protected Border PreviewPanel(UIElement content, double padding = GnSpacing.L) =>
        Surface(content, GnToken.BgInset, GnRadius.Card, padding: new Thickness(padding));

    /// <summary>A raised mini card inside a preview (a message, a banner).</summary>
    protected Border PreviewCard(UIElement content) => Surface(content, GnToken.BgRaised, GnRadius.Sheet, padding: new Thickness(GnSpacing.M));

    protected Ellipse Dot(GnToken token, double size = 8) => new() { Width = size, Height = size, Fill = T.Brush(token), VerticalAlignment = VerticalAlignment.Center };

    protected Ellipse Dot(Func<AccountTint> tint, double size = 10) => new() { Width = size, Height = size, Fill = T.Tint(tint), VerticalAlignment = VerticalAlignment.Center };

    protected Grid Disc(UIElement content, double size, GnToken background)
    {
        var grid = new Grid { Width = size, Height = size };
        grid.Children.Add(new Ellipse { Width = size, Height = size, Fill = T.Brush(background) });
        ((FrameworkElement)content).HorizontalAlignment = HorizontalAlignment.Center;
        grid.Children.Add(content);
        return grid;
    }

    /// <summary>The small round badge with a number that links a control to its place in a preview.</summary>
    protected Grid NumberBadge(int number, double opacity = 1)
    {
        var badge = Disc(Text(number.ToString(System.Globalization.CultureInfo.InvariantCulture), GnToken.OnAcc, 10, FontWeights.Bold), 18, GnToken.AccP);
        badge.Opacity = opacity;
        AutomationProperties.SetName(badge, $"Marker {number}");
        return badge;
    }

    protected Border KeyChip(string text)
    {
        var chip = Surface(Text(text, GnToken.Text2, GnFont.Mono, FontWeights.Medium, mono: true), GnToken.BgInset, GnRadius.Chip + 2, padding: new Thickness(7, 2, 7, 2));
        chip.MinWidth = 22;
        chip.VerticalAlignment = VerticalAlignment.Center;
        return chip;
    }

    /// <summary>+, minus and a count under a list in a card.</summary>
    protected Grid ListFooter(string count, bool canRemove, Action add, Action remove)
    {
        var grid = new Grid { Height = 40, Padding = new Thickness(GnSpacing.S, 0, GnSpacing.L, 0), ColumnSpacing = GnSpacing.S };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var plus = IconButton("\uE710", "Add", add);
        var minus = IconButton("\uE738", "Remove", remove);
        minus.IsEnabled = canRemove;
        Grid.SetColumn(minus, 1);
        var label = Text(count, GnToken.Text3);
        label.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(label, 2);
        grid.Children.Add(plus);
        grid.Children.Add(minus);
        grid.Children.Add(label);
        return grid;
    }

    /// <summary>A status dot with text ("not found").</summary>
    protected Ellipse StatusDot(CliState? state) => Dot(state switch
    {
        CliState.Ready => GnToken.Ok,
        CliState.Problem => GnToken.Danger,
        _ => GnToken.Text3,
    });

    // Dialogs and regions

    protected ContentDialog Dialog(string title, UIElement content, string? primary, string close = "Cancel")
    {
        var theme = Host.Theme;
        var dialog = new ContentDialog
        {
            XamlRoot = Host.XamlRoot,
            RequestedTheme = theme,
            Title = title,
            Content = content,
            CloseButtonText = close,
            DefaultButton = primary is null ? ContentDialogButton.Close : ContentDialogButton.Primary,
            Background = T.Brush(GnToken.BgRaised),
            Foreground = T.Brush(GnToken.Text),
        };
        if (primary is not null)
        {
            dialog.PrimaryButtonText = primary;
        }

        return dialog;
    }

    /// <summary>A region that is rebuilt when its state changes (the AI rows, the lists); each build has its own colour hooks.</summary>
    protected RebuildHost Region(Func<UIElement> build) => new(this, build);

    internal sealed class RebuildHost
    {
        private readonly PaneBase _pane;
        private readonly Func<UIElement> _build;
        private ThemeBinder? _binder;

        public RebuildHost(PaneBase pane, Func<UIElement> build)
        {
            _pane = pane;
            _build = build;
            Root = new Border();
            Rebuild();
        }

        public Border Root { get; }

        public void Rebuild()
        {
            var parent = _pane.T;
            _binder?.Detach();
            _binder = parent.Child();
            _pane.T = _binder;
            try
            {
                Root.Child = _build();
            }
            finally
            {
                _pane.T = parent;
            }
        }
    }
}
