using GNative.App.Settings;
using GNative.Desktop.Composer;
using GNative.Desktop.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace GNative.App.Composer;

/// <summary>
/// The AI bar above the editor (Ctrl+J, "/" in an empty body, "Draft with AI"): a description box that writes a draft or changes the
/// text already there, with Stop while writing, the quick changes, undo and redo of the AI's changes, a rating and the failure messages.
/// </summary>
internal sealed class ComposerAiBar : UserControl
{
    private readonly Border _frame = new();
    private readonly ComposerSession _session;
    private readonly ThemeBinder _theme;
    private readonly Action _openAiSettings;
    private readonly TextBox _prompt = new();

    public ComposerAiBar(ComposerSession session, ThemeBinder theme, Action openAiSettings)
    {
        _session = session;
        _theme = theme;
        _openAiSettings = openAiSettings;
        _frame.CornerRadius = new CornerRadius(GnRadius.Field);
        _frame.BorderThickness = new Thickness(1);
        _frame.Padding = new Thickness(10, 8, 10, 8);
        Margin = new Thickness(0, 0, 0, 8);
        _frame.Background = theme.Brush(GnToken.BgInset);
        _frame.BorderBrush = theme.Brush(GnToken.Border);
        Content = _frame;
        _prompt.AcceptsReturn = false;
        _prompt.BorderThickness = new Thickness(0);
        _prompt.Background = null;
        _prompt.Foreground = theme.Brush(GnToken.Text);
        _prompt.FontSize = GnFont.Control;
        _prompt.TextChanged += (_, _) => session.Model.AiPrompt = _prompt.Text;
        _prompt.KeyDown += async (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                args.Handled = true;
                await session.SubmitAiAsync();
            }
            else if (args.Key == VirtualKey.Escape)
            {
                args.Handled = true;
                session.CloseAiBar();
            }
        };
        AutomationProperties.SetName(_prompt, "Describe your message to the AI");
        Render();
    }

    public void Render()
    {
        Visibility = _session.Model.IsAiBarOpen ? Visibility.Visible : Visibility.Collapsed;
        if (!_session.Model.IsAiBarOpen)
        {
            return;
        }

        var writing = _session.Model.IsAiWriting;
        _prompt.PlaceholderText = _session.AiStage == AiBarStage.Refine ? "Describe your change" : "Describe your message";
        _prompt.IsEnabled = !writing;
        if (_prompt.Text != _session.Model.AiPrompt)
        {
            _prompt.Text = _session.Model.AiPrompt;
        }

        var stack = new StackPanel { Spacing = 8 };
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var spark = Icon("\uE945", 14, GnToken.AccN);
        spark.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(spark, 0);
        Grid.SetColumn(_prompt, 1);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        Grid.SetColumn(actions, 2);
        if (writing)
        {
            actions.Children.Add(ActionButton("Stop", "\uE71A", _session.StopAi));
        }
        else
        {
            actions.Children.Add(IconButton("\uE74A", "Write", () => _ = _session.SubmitAiAsync()));
            actions.Children.Add(IconButton("\uE7A7", "Undo AI change", () => _ = _session.UndoAiAsync(), _session.AiCanUndo));
            actions.Children.Add(IconButton("\uE7A6", "Redo AI change", () => _ = _session.RedoAiAsync(), _session.AiCanRedo));
            actions.Children.Add(IconButton("\uE711", "Close", _session.CloseAiBar));
        }

        top.Children.Add(spark);
        if (_prompt.Parent is Panel old)
        {
            old.Children.Remove(_prompt);
        }

        top.Children.Add(_prompt);
        top.Children.Add(actions);
        stack.Children.Add(top);

        if (_session.AiNotConfigured)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(Label("No AI provider is set up yet."));
            row.Children.Add(Chip("Set up AI…", () => _openAiSettings()));
            stack.Children.Add(row);
        }
        else if (_session.AiError is { } error)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var message = Label(error);
            message.Foreground = _theme.Brush(GnToken.Danger);
            row.Children.Add(message);
            row.Children.Add(Chip("Retry", () => _ = _session.RetryAiAsync()));
            stack.Children.Add(row);
        }
        else if (_session.AiStage == AiBarStage.Refine && !writing)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(Chip("Polish", () => _ = _session.ApplyAsync(AiRefineAction.Polish)));
            var more = Chip("More", () => { });
            var flyout = new MenuFlyout();
            foreach (var action in AiRefineActions.Menu)
            {
                var item = new MenuFlyoutItem { Text = action.Title() };
                var chosen = action;
                item.Click += (_, _) => _ = _session.ApplyAsync(chosen);
                flyout.Items.Add(item);
            }

            more.Flyout = flyout;
            row.Children.Add(more);
            row.Children.Add(IconButton("\uE8E1", "Good result", () => _session.Rate(AiFeedback.Up), true, _session.Feedback == AiFeedback.Up));
            row.Children.Add(IconButton("\uE8E0", "Poor result", () => _session.Rate(AiFeedback.Down), true, _session.Feedback == AiFeedback.Down));
            stack.Children.Add(row);
        }

        _frame.Child = stack;
    }

    private TextBlock Label(string text)
    {
        var block = new TextBlock { Text = text, FontSize = GnFont.Hint, VerticalAlignment = VerticalAlignment.Center };
        block.Foreground = _theme.Brush(GnToken.Text2);
        return block;
    }

    private FontIcon Icon(string glyph, double size, GnToken token) => new()
    {
        Glyph = glyph,
        FontSize = size,
        FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        Foreground = _theme.Brush(token),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private Button IconButton(string glyph, string label, Action click, bool enabled = true, bool selected = false)
    {
        var button = new Button
        {
            Content = Icon(glyph, 12, selected ? GnToken.AccN : GnToken.Text2),
            Padding = new Thickness(8, 6, 8, 6),
            IsEnabled = enabled,
            Background = null,
            BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        button.Click += (_, _) => click();
        return button;
    }

    private Button ActionButton(string label, string glyph, Action click)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(Icon(glyph, 11, GnToken.Text));
        row.Children.Add(Label(label));
        var button = new Button { Content = row, Padding = new Thickness(10, 4, 10, 4) };
        button.Click += (_, _) => click();
        return button;
    }

    private Button Chip(string text, Action click)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = text, FontSize = GnFont.Hint, Foreground = _theme.Brush(GnToken.Text) },
            Padding = new Thickness(10, 3, 10, 3),
            CornerRadius = new CornerRadius(GnRadius.Chip + 8),
        };
        button.Click += (_, _) => click();
        return button;
    }
}
