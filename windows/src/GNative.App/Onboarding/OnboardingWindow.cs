using GNative.App.Shell;
using GNative.App.Theming;
using GNative.Desktop.Design;
using GNative.Desktop.Onboarding;
using GNative.Desktop.Shell;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace GNative.App.Onboarding;

/// <summary>
/// The first-run window, 680 by 460: the steps on the left, the current one on the right (OnboardingView.swift). In
/// <see cref="OnboardingMode.AddInbox"/> only the inbox step shows, in a narrower window. All state is in <see cref="OnboardingModel"/>;
/// this only draws it with the theme tokens.
/// </summary>
internal sealed class OnboardingWindow : Window
{
    private const int Height = 460;

    private readonly OnboardingModel _model;
    private readonly ElementTheme _theme;
    private readonly Grid _root = new();
    private readonly StackPanel _steps = new() { Spacing = 4, Margin = new Thickness(18, 52, 18, 0) };
    private readonly StackPanel _content = new() { Spacing = 0, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(44, 52, 32, 0) };
    private (OnboardingStep Step, InboxEntry Entry, string? Problem, int Accounts) _rendered;
    private bool _hasRendered;
    private Button? _next;
    private Border? _workspaceTag;
    private TextBox? _email;
    private PasswordBox? _password;
    private TextBlock? _passwordHint;

    public OnboardingWindow(OnboardingModel model, ElementTheme theme)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        _theme = theme;
        var firstRun = model.Mode == OnboardingMode.FirstRun;
        Title = firstRun ? "Welcome to Copera Mail" : "Add your inboxes";
        _root.RequestedTheme = theme;
        _root.Background = Tok(GnToken.BgSurface);
        if (firstRun)
        {
            _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
            _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
            var side = new Grid { Background = Tok(GnToken.BgRail) };
            side.Children.Add(_steps);
            _root.Children.Add(side);
            var rule = new Microsoft.UI.Xaml.Shapes.Rectangle { Fill = Tok(GnToken.Border) };
            Grid.SetColumn(rule, 1);
            _root.Children.Add(rule);
        }
        else
        {
            _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
            _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        }

        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_content, 2);
        _root.Children.Add(_content);
        Content = _root;
        ExtendsContentIntoTitleBar = true;
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new SizeInt32(firstRun ? 680 : 470, Height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
        }

        _model.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(OnModelChanged);
        _model.Finished += _ => DispatcherQueue.TryEnqueue(Close);
        Closed += (_, _) => _model.WindowClosed();
        Render();
    }

    private Brush Tok(GnToken token) => ThemeResources.Brush(token, _theme);

    private (OnboardingStep, InboxEntry, string?, int) Key() => (_model.Step, _model.Entry, _model.Problem, _model.Accounts.Count);

    /// <summary>Typing changes the model on every key: only a real change of step redraws, so the text box keeps its focus.</summary>
    private void OnModelChanged()
    {
        if (!_hasRendered || Key() != _rendered)
        {
            Render();
            return;
        }

        UpdateInline();
    }

    private void UpdateInline()
    {
        if (_next is not null)
        {
            _next.IsEnabled = _model.Entry switch
            {
                InboxEntry.Email => _model.EmailIsValid,
                InboxEntry.Password => _model.PasswordIsComplete,
                _ => true,
            };
        }

        if (_passwordHint is not null)
        {
            _passwordHint.Visibility = _model.ShowsPasswordFormatHint ? Visibility.Visible : Visibility.Collapsed;
        }

        if (_workspaceTag is not null)
        {
            _workspaceTag.Visibility = _model.IsWorkspace ? Visibility.Visible : Visibility.Collapsed;
            if (_email is not null)
            {
                // The text stops where the tag starts.
                _email.Padding = new Thickness(12, 8, _model.IsWorkspace ? 136 : 12, 8);
            }
        }
    }

    private void Render()
    {
        _rendered = Key();
        _hasRendered = true;
        _next = null;
        _workspaceTag = null;
        _email = null;
        _password = null;
        _passwordHint = null;
        _content.Margin = new Thickness(44, 52, 32, 0);
        RenderSteps();
        _content.Children.Clear();
        if (_model.Step == OnboardingStep.Account)
        {
            RenderInboxStep();
        }
        else
        {
            RenderGenericStep();
        }

        UpdateInline();
        var focus = (Control?)_email ?? _password;
        if (focus is not null)
        {
            DispatcherQueue.TryEnqueue(() => _ = focus.Focus(FocusState.Programmatic));
        }
    }

    // The list on the left

    private void RenderSteps()
    {
        _steps.Children.Clear();
        foreach (var step in Enum.GetValues<OnboardingStep>())
        {
            var progress = _model.ProgressOf(step);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Padding = new Thickness(8, 6, 8, 6) };
            var mark = new Grid { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
            mark.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 18,
                Height = 18,
                StrokeThickness = 2,
                Stroke = progress == OnboardingProgress.Done ? null : Tok(progress == OnboardingProgress.Current ? GnToken.Text : GnToken.Text3),
                Fill = progress == OnboardingProgress.Done ? Tok(GnToken.AccP) : null,
            });
            if (progress == OnboardingProgress.Done)
            {
                mark.Children.Add(new FontIcon
                {
                    Glyph = "\uE73E",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 9,
                    Foreground = Tok(GnToken.OnAcc),
                });
            }

            row.Children.Add(mark);
            row.Children.Add(new TextBlock
            {
                Text = step.Title(),
                FontSize = 13,
                FontWeight = progress == OnboardingProgress.Current ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = Tok(progress == OnboardingProgress.Current ? GnToken.Text : progress == OnboardingProgress.Done ? GnToken.Text2 : GnToken.Text3),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var state = progress == OnboardingProgress.Done ? "done" : progress == OnboardingProgress.Current ? "current step" : "next";
            AutomationProperties.SetName(row, $"{step.Title()}, {state}");
            _steps.Children.Add(row);
        }
    }

    // Welcome, notifications, default mail, ready

    private void RenderGenericStep()
    {
        var step = _model.Step;
        AddTitle(step switch
        {
            OnboardingStep.Welcome => "Welcome to Copera Mail",
            OnboardingStep.Notifications => "Stay in the Loop",
            OnboardingStep.DefaultMail => "Make Copera Mail Your Mail App",
            _ => "You\u2019re All Set",
        });
        AddSubtitle(step switch
        {
            OnboardingStep.Welcome => "A fast, native Gmail client for your PC.",
            OnboardingStep.Notifications => "Get a notification when new mail arrives, with quick actions to archive, mark as read or trash. You can change this anytime in Settings.",
            OnboardingStep.DefaultMail => "Open email links from your browser and other apps in Copera Mail. Windows asks you to choose the app yourself; you can change this anytime in Settings, under General.",
            _ => "Your mail is syncing. Your messages will show up in the window in a moment.",
        });
        if (step != OnboardingStep.Welcome && _model.Account is { } account)
        {
            _content.Children.Add(Chip(account, check: false, margin: new Thickness(0, 0, 0, 0)));
        }

        var buttons = ButtonRow(22);
        switch (step)
        {
            case OnboardingStep.Welcome:
                buttons.Children.Add(Primary("Continue", () => _model.Start()));
                break;
            case OnboardingStep.Notifications:
                buttons.Children.Add(Secondary("Not Now", () => _model.Skip()));
                buttons.Children.Add(Primary("Allow Notifications", () => _ = _model.AllowNotificationsAsync()));
                break;
            case OnboardingStep.DefaultMail:
                buttons.Children.Add(Secondary("Not Now", () => _model.Skip()));
                buttons.Children.Add(Primary("Make Default", () => _model.MakeDefault()));
                break;
            default:
                buttons.Children.Add(Primary("Open Mailbox", () => _model.OpenMailbox()));
                break;
        }

        _content.Children.Add(buttons);
    }

    // "Add your inboxes"

    private void RenderInboxStep()
    {
        AddTitle(_model.Entry switch
        {
            InboxEntry.Connecting => "Connecting\u2026",
            InboxEntry.Connected => _model.Accounts.Count > 1 ? "Inboxes connected" : "Inbox connected",
            _ => "Add your inboxes",
        });
        AddSubtitle(_model.Entry switch
        {
            InboxEntry.Email => "Gmail and Google Workspace for now. Copera Mail signs in with an app password, so Google never needs to approve it.",
            InboxEntry.Password => "Copera Mail can't use your Google password. Google makes a separate 16-letter app password for it.",
            InboxEntry.Connecting => "Checking the app password with Google.",
            _ => "Your mail starts syncing as soon as you continue.",
        });
        switch (_model.Entry)
        {
            case InboxEntry.Email:
                RenderEmail();
                break;
            case InboxEntry.Password:
                RenderPassword();
                break;
            case InboxEntry.Connecting:
                RenderConnecting();
                break;
            default:
                RenderConnected();
                break;
        }
    }

    private void RenderEmail()
    {
        var field = new Grid { MaxWidth = 380, HorizontalAlignment = HorizontalAlignment.Stretch };
        _email = AppPasswordViews.CreateEmailBox(Tok, _model.Email);
        _email.TextChanged += (_, _) => _model.Email = _email.Text;
        _email.KeyDown += (_, args) => Submit(args, () => _model.ContinueWithEmail());
        field.Children.Add(_email);
        _workspaceTag = AppPasswordViews.WorkspaceTag(Tok);
        _workspaceTag.HorizontalAlignment = HorizontalAlignment.Right;
        _workspaceTag.Margin = new Thickness(0, 0, 10, 0);
        _workspaceTag.IsHitTestVisible = false;
        AutomationProperties.SetName(_workspaceTag, "Google Workspace address");
        field.Children.Add(_workspaceTag);
        _content.Children.Add(field);
        if (_model.Accounts.Count > 0)
        {
            _content.Children.Add(Chips(check: false, new Thickness(0, 14, 0, 0)));
        }

        var buttons = ButtonRow(22);
        if (_model.Accounts.Count == 0)
        {
            buttons.Children.Add(Secondary(_model.Mode == OnboardingMode.AddInbox ? "Cancel" : "Not Now", () => _model.Skip()));
        }

        _next = Primary("Continue", () => _model.ContinueWithEmail());
        buttons.Children.Add(_next);
        _content.Children.Add(buttons);
    }

    private const string PasswordPlaceholder = "xxxx xxxx xxxx xxxx";

    private void RenderPassword()
    {
        // Two steps, the hint and the buttons need the 16 px the other steps keep under the title bar.
        _content.Margin = new Thickness(44, 36, 32, 0);
        _content.Children.Add(Chip(_model.Email, check: false, margin: new Thickness(0, 0, 0, 10)));

        var open = new StackPanel { Spacing = 4 };
        var openRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        openRow.Children.Add(AppPasswordViews.OpenGoogleButton(Tok));
        var steps = AppPasswordViews.StepByStepLink(Tok, () => _ = AppPasswordViews.ShowStepsAsync(_root.XamlRoot, _theme, Tok));
        steps.VerticalAlignment = VerticalAlignment.Center;
        openRow.Children.Add(steps);
        open.Children.Add(openRow);
        open.Children.Add(new TextBlock
        {
            Text = "Google asks for 2-Step Verification first. Name it Copera Mail.",
            FontSize = GnFont.Hint,
            Foreground = Tok(GnToken.Text2),
            TextWrapping = TextWrapping.Wrap,
        });
        _content.Children.Add(AppPasswordViews.NumberedStep(Tok, 1, "Create an app password in your Google account.", open));

        _password = AppPasswordViews.CreatePasswordBox(Tok, _model.Password, PasswordPlaceholder, "App password");
        _password.MaxWidth = 380;
        _password.HorizontalAlignment = HorizontalAlignment.Stretch;
        _password.PasswordChanged += (_, _) => _model.Password = _password.Password;
        _password.KeyDown += (_, args) => Submit(args, () => _ = ConnectGuardedAsync());
        var field = new StackPanel { Spacing = 6 };
        field.Children.Add(_password);
        _passwordHint = new TextBlock
        {
            Text = OnboardingModel.PasswordFormatHint,
            FontSize = GnFont.Hint,
            Foreground = Tok(GnToken.Text2),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 380,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        field.Children.Add(_passwordHint);
        var stepTwo = AppPasswordViews.NumberedStep(Tok, 2, "Paste the 16 letters Google shows you.", field);
        stepTwo.Margin = new Thickness(0, 12, 0, 0);
        _content.Children.Add(stepTwo);
        if (_model.Problem is { } problem)
        {
            _content.Children.Add(new TextBlock
            {
                Text = problem,
                FontSize = GnFont.Hint,
                Foreground = Tok(GnToken.Danger),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 380,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(34, 6, 0, 0),
            });
        }

        var buttons = ButtonRow(14);
        buttons.Children.Add(Secondary("Back", () => _model.BackToEmail()));
        _next = Primary("Connect", () => _ = ConnectGuardedAsync());
        buttons.Children.Add(_next);
        _content.Children.Add(buttons);
    }

    private void RenderConnecting()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(new ProgressRing { IsActive = true, Width = 18, Height = 18 });
        row.Children.Add(new TextBlock { Text = _model.Email, FontSize = 14, Foreground = Tok(GnToken.Text2), VerticalAlignment = VerticalAlignment.Center });
        _content.Children.Add(row);
        var buttons = ButtonRow(22);
        buttons.Children.Add(Secondary("Cancel", () => _model.CancelConnect()));
        _content.Children.Add(buttons);
    }

    private void RenderConnected()
    {
        _content.Children.Add(Chips(check: true, new Thickness(0)));
        var buttons = ButtonRow(22);
        buttons.Children.Add(Secondary("Add another inbox", () => _model.AddAnother()));
        buttons.Children.Add(Primary("Continue", () => _model.FinishInboxes()));
        _content.Children.Add(buttons);
    }

    // Parts

    private void AddTitle(string text)
    {
        var title = new TextBlock
        {
            Text = text,
            FontSize = 28,
            FontWeight = FontWeights.SemiBold,
            Foreground = Tok(GnToken.Text),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        };
        AutomationProperties.SetName(title, text);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        _content.Children.Add(title);
    }

    private void AddSubtitle(string text) => _content.Children.Add(new TextBlock
    {
        Text = text,
        FontSize = 14.5,
        LineHeight = 21,
        Foreground = Tok(GnToken.Text2),
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 380,
        HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(0, 0, 0, 20),
    });

    private StackPanel ButtonRow(double top) => new() { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, top, 0, 0) };

    private Border Chip(string email, bool check, Thickness margin)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 9, Height = 9, Fill = Tok(GnToken.AccP), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = email, FontSize = 14, Foreground = Tok(GnToken.Text2), VerticalAlignment = VerticalAlignment.Center });
        var chip = new Border
        {
            Child = row,
            Height = 34,
            Padding = new Thickness(16, 0, 16, 0),
            CornerRadius = new CornerRadius(17),
            BorderThickness = new Thickness(1.5),
            BorderBrush = Tok(GnToken.Border),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = margin,
        };
        AutomationProperties.SetName(chip, check ? email + ", connected" : email);
        return chip;
    }

    private StackPanel Chips(bool check, Thickness margin)
    {
        var list = new StackPanel { Spacing = 8, Margin = margin };
        foreach (var email in _model.Accounts)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (check)
            {
                row.Children.Add(new FontIcon
                {
                    Glyph = "\uE73E",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 14,
                    Foreground = Tok(GnToken.Ok),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }

            row.Children.Add(Chip(email, check, new Thickness(0)));
            list.Children.Add(row);
        }

        return list;
    }

    private Button Primary(string text, Action click)
    {
        var button = Styled(new Button { Content = text, Height = 32, Padding = new Thickness(18, 0, 18, 0), FontWeight = FontWeights.SemiBold }, GnToken.Btn, GnToken.OnBtn, null);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    private Button Secondary(string text, Action click)
    {
        var button = Styled(new Button { Content = text, Height = 32, Padding = new Thickness(16, 0, 16, 0), BorderThickness = new Thickness(1) }, GnToken.BgRaised, GnToken.Text, GnToken.Border);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    private Button Styled(Button button, GnToken background, GnToken foreground, GnToken? border)
    {
        button.Resources["ButtonBackgroundDisabled"] = Tok(GnToken.BgHover);
        button.Resources["ButtonForegroundDisabled"] = Tok(GnToken.Text3);
        button.Resources["ButtonBorderBrushDisabled"] = Tok(GnToken.BgHover);
        foreach (var state in new[] { string.Empty, "PointerOver", "Pressed" })
        {
            button.Resources["ButtonBackground" + state] = Tok(background);
            button.Resources["ButtonForeground" + state] = Tok(foreground);
            button.Resources["ButtonBorderBrush" + state] = border is { } token ? Tok(token) : Tok(background);
        }

        button.CornerRadius = new CornerRadius(GnRadius.Control);
        button.MinHeight = 0;
        button.MinWidth = 0;
        return button;
    }

    /// <summary>
    /// "Connect": the model turns every connector failure into a message; anything else (a disk or database error after the password was
    /// accepted) would leave "Connecting…" on screen for good, so it goes to the crash log and the step returns to the password.
    /// </summary>
    private Task ConnectGuardedAsync() => UiTasks.RunAsync(_model.ConnectAsync, _ => _model.CancelConnect());

    private static void Submit(KeyRoutedEventArgs args, Action run)
    {
        if (args.Key == VirtualKey.Enter)
        {
            args.Handled = true;
            run();
        }
    }
}
