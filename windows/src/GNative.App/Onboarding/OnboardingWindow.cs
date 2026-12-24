using GNative.App.Theming;
using GNative.Desktop.Design;
using GNative.Desktop.Onboarding;
using GNative.Desktop.Shell;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace GNative.App.Onboarding;

/// <summary>
/// The first-run window, 680 by 460: the steps on the left, the current one on the right (OnboardingView.swift). All state is in
/// <see cref="OnboardingModel"/>; this only draws it with the theme tokens.
/// </summary>
internal sealed class OnboardingWindow : Window
{
    private const int Width = 680;
    private const int Height = 460;

    private readonly OnboardingModel _model;
    private readonly ElementTheme _theme;
    private readonly Grid _root = new();
    private readonly StackPanel _steps = new() { Spacing = 4, Margin = new Thickness(18, 52, 18, 0) };
    private readonly StackPanel _content = new() { Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(40, 0, 40, 0) };
    private readonly TextBlock _title = new() { FontSize = 24, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _body = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _message = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 14, 0, 0) };

    public OnboardingWindow(OnboardingModel model, ElementTheme theme)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        _theme = theme;
        Title = "Welcome to gnative";
        _root.RequestedTheme = theme;
        _root.Background = ThemeResources.Brush(GnToken.BgSurface, theme);
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var side = new Grid { Background = ThemeResources.Brush(GnToken.BgSide, theme) };
        side.Children.Add(_steps);
        _root.Children.Add(side);
        var rule = new Microsoft.UI.Xaml.Shapes.Rectangle { Fill = ThemeResources.Brush(GnToken.Border, theme) };
        Grid.SetColumn(rule, 1);
        _root.Children.Add(rule);
        Grid.SetColumn(_content, 2);
        _content.Children.Add(_title);
        _content.Children.Add(_body);
        _content.Children.Add(_message);
        _content.Children.Add(_buttons);
        _root.Children.Add(_content);
        Content = _root;
        ExtendsContentIntoTitleBar = true;
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new SizeInt32(Width, Height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
        }

        _model.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(Render);
        _model.Finished += (_, _) => DispatcherQueue.TryEnqueue(Close);
        Render();
    }

    private void Render()
    {
        _title.Text = _model.Title;
        _title.Foreground = ThemeResources.Brush(GnToken.Text, _theme);
        _body.Text = _model.Body;
        _body.Foreground = ThemeResources.Brush(GnToken.Text2, _theme);
        _message.Text = _model.Message;
        _message.Foreground = ThemeResources.Brush(GnToken.Danger, _theme);
        _message.Visibility = _model.Message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(_title, _model.Title);

        _steps.Children.Clear();
        foreach (var step in Enum.GetValues<OnboardingStep>())
        {
            var progress = _model.Flow.ProgressOf(step);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Padding = new Thickness(8, 6, 8, 6) };
            row.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = ThemeResources.Brush(progress == OnboardingProgress.Done ? GnToken.Ok : progress == OnboardingProgress.Current ? GnToken.Text : GnToken.Text3, _theme),
            });
            row.Children.Add(new TextBlock
            {
                Text = step.Title(),
                FontSize = 13,
                FontWeight = progress == OnboardingProgress.Current ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = ThemeResources.Brush(progress == OnboardingProgress.Upcoming ? GnToken.Text3 : GnToken.Text, _theme),
            });
            _steps.Children.Add(row);
        }

        _buttons.Children.Clear();
        if (_model.SecondaryText is { } secondary)
        {
            var button = new Button { Content = secondary };
            AutomationProperties.SetName(button, secondary);
            button.Click += (_, _) => _model.Secondary();
            _buttons.Children.Add(button);
        }

        if (_model.ShowsCopyLink)
        {
            var copy = new Button { Content = "Copy Link" };
            AutomationProperties.SetName(copy, "Copy Link");
            copy.Click += (_, _) => _model.CopyLink();
            _buttons.Children.Add(copy);
        }

        var primary = new Button
        {
            Content = _model.PrimaryText,
            Background = ThemeResources.Brush(GnToken.Btn, _theme),
            Foreground = ThemeResources.Brush(GnToken.OnBtn, _theme),
        };
        AutomationProperties.SetName(primary, _model.PrimaryText);
        primary.Click += async (_, _) => await _model.PrimaryAsync();
        _buttons.Children.Add(primary);
    }
}
