using GNative.Desktop.Design;
using GNative.Desktop.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace GNative.App.Onboarding;

/// <summary>
/// The pieces shared by "Add your inboxes" and "Update app password" (AppPasswordViews.swift): the email and password fields, the help
/// footer and the step-by-step dialog. Colours come from a brush lookup, so the onboarding window (fixed theme) and Settings (live
/// theme binder) both use the tokens.
/// </summary>
internal static class AppPasswordViews
{
    /// <summary>The numbered steps of the guide.</summary>
    public static IReadOnlyList<string> Steps { get; } =
    [
        "Turn on 2-Step Verification for your Google account.",
        "Open the App passwords page in your Google account.",
        "Name the app password \u201CCopera Mail\u201D.",
        "Copy the 16 letters Google shows.",
        "Paste them into Copera Mail.",
    ];

    public static IReadOnlyList<string> Notes { get; } =
    [
        "Workspace admins can turn app passwords off.",
        "Changing your Google password revokes every app password.",
        "Each account needs its own app password.",
    ];

    public static void OpenAppPasswordsPage() => _ = Launcher.LaunchUriAsync(LiveOnboardingEffects.AppPasswordsPage);

    /// <summary>Colours a text box with the tokens (bg-inset, radius 8).</summary>
    public static T Inset<T>(T box, Func<GnToken, Brush> brush, string name)
        where T : Control
    {
        box.FontSize = 14;
        box.CornerRadius = new CornerRadius(GnRadius.Field);
        box.MinHeight = 36;
        box.Padding = new Thickness(12, 8, 12, 8);
        box.BorderThickness = new Thickness(1);
        var inset = brush(GnToken.BgInset);
        foreach (var state in new[] { string.Empty, "PointerOver", "Focused" })
        {
            box.Resources["TextControlBackground" + state] = inset;
            box.Resources["TextControlForeground" + state] = brush(GnToken.Text);
            box.Resources["TextControlPlaceholderForeground" + state] = brush(GnToken.Text3);
            box.Resources["TextControlBorderBrush" + state] = state.Length == 0 || state == "PointerOver" ? brush(GnToken.Border) : brush(GnToken.Text3);
        }

        AutomationProperties.SetName(box, name);
        return box;
    }

    /// <summary>The address field (the "Google Workspace" tag is the caller's: it follows the text).</summary>
    public static TextBox CreateEmailBox(Func<GnToken, Brush> brush, string text)
    {
        var box = Inset(new TextBox { Text = text, PlaceholderText = "Email address", InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.EmailSmtpAddress) } } }, brush, "Email address");
        box.IsSpellCheckEnabled = false;
        return box;
    }

    /// <summary>The app password field: spaces are accepted (Google shows the letters in groups) and stripped when connecting.</summary>
    public static PasswordBox CreatePasswordBox(Func<GnToken, Brush> brush, string text, string placeholder = "App password", string? accessibleName = null)
    {
        var box = Inset(new PasswordBox { Password = text, PlaceholderText = placeholder, FontFamily = new FontFamily(GnFont.MonoFamily) }, brush, accessibleName ?? placeholder);
        box.PasswordRevealMode = PasswordRevealMode.Peek;
        return box;
    }

    /// <summary>"Google Workspace" capsule next to a custom-domain address.</summary>
    public static Border WorkspaceTag(Func<GnToken, Brush> brush) => new()
    {
        Background = brush(GnToken.BgRaised),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(8, 0, 8, 0),
        Height = 20,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = "Google Workspace", FontSize = GnFont.Hint, Foreground = brush(GnToken.Text2), VerticalAlignment = VerticalAlignment.Center },
    };

    /// <summary>What the password needs, the link to Google and the step-by-step dialog.</summary>
    public static StackPanel Help(Func<GnToken, Brush> brush, Action showSteps)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock
        {
            Text = "Needs 2-Step Verification and an app password.",
            FontSize = GnFont.Hint,
            Foreground = brush(GnToken.Text2),
            TextWrapping = TextWrapping.Wrap,
        });
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        links.Children.Add(Link("Open App passwords", brush, OpenAppPasswordsPage));
        links.Children.Add(Link("Step by step", brush, showSteps));
        panel.Children.Add(links);
        return panel;
    }

    /// <summary>The numbered circle (the same look as the steps dialog) beside a step's content.</summary>
    public static Grid NumberedStep(Func<GnToken, Brush> brush, int number, string text, UIElement? below)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var circle = new Grid { Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Top };
        circle.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 22, Height = 22, Fill = brush(GnToken.AccP) });
        circle.Children.Add(new TextBlock
        {
            Text = number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Foreground = brush(GnToken.OnAcc),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var column = new StackPanel { Spacing = 6 };
        column.Children.Add(new TextBlock { Text = text, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = brush(GnToken.Text), TextWrapping = TextWrapping.Wrap, MinHeight = 22, VerticalAlignment = VerticalAlignment.Center });
        if (below is not null)
        {
            column.Children.Add(below);
        }

        Grid.SetColumn(column, 1);
        row.Children.Add(circle);
        row.Children.Add(column);
        AutomationProperties.SetName(row, $"Step {number}: {text}");
        return row;
    }

    /// <summary>The primary button that opens Google's App Passwords page.</summary>
    public static Button OpenGoogleButton(Func<GnToken, Brush> brush)
    {
        const string Label = "Open Google App Passwords";
        var button = new Button { Content = Label, Height = 32, Padding = new Thickness(16, 0, 16, 0), FontWeight = FontWeights.SemiBold, MinHeight = 0, MinWidth = 0, CornerRadius = new CornerRadius(GnRadius.Control) };
        foreach (var state in new[] { string.Empty, "PointerOver", "Pressed" })
        {
            button.Resources["ButtonBackground" + state] = brush(GnToken.Btn);
            button.Resources["ButtonForeground" + state] = brush(GnToken.OnBtn);
            button.Resources["ButtonBorderBrush" + state] = brush(GnToken.Btn);
        }

        AutomationProperties.SetName(button, Label);
        button.Click += (_, _) => OpenAppPasswordsPage();
        return button;
    }

    /// <summary>The "Step by step" link that opens the steps dialog.</summary>
    public static Button StepByStepLink(Func<GnToken, Brush> brush, Action showSteps) => Link("Step by step", brush, showSteps);

    private static Button Link(string text, Func<GnToken, Brush> brush, Action click)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = text, FontSize = GnFont.Hint, FontWeight = FontWeights.SemiBold, Foreground = brush(GnToken.AccP) },
            Background = null,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            MinHeight = 0,
            MinWidth = 0,
        };
        foreach (var state in new[] { string.Empty, "PointerOver", "Pressed" })
        {
            button.Resources["ButtonBackground" + state] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.Resources["ButtonBorderBrush" + state] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }

        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>The five steps and the notes, in a dialog: "Open App passwords" and "Done".</summary>
    public static async Task ShowStepsAsync(XamlRoot? root, ElementTheme theme, Func<GnToken, Brush> brush)
    {
        if (root is null)
        {
            return;
        }

        var list = new StackPanel { Spacing = 10 };
        for (var index = 0; index < Steps.Count; index++)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var number = new Grid { Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Top };
            number.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 22, Height = 22, Fill = brush(GnToken.AccP) });
            number.Children.Add(new TextBlock
            {
                Text = (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = brush(GnToken.OnAcc),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
            var text = new TextBlock { Text = Steps[index], FontSize = 13.5, Foreground = brush(GnToken.Text), TextWrapping = TextWrapping.Wrap, MinHeight = 22, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(text, 1);
            row.Children.Add(number);
            row.Children.Add(text);
            AutomationProperties.SetName(row, $"Step {index + 1}: {Steps[index]}");
            list.Children.Add(row);
        }

        var notes = new StackPanel { Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var note in Notes)
        {
            notes.Children.Add(new TextBlock { Text = "\u2022 " + note, FontSize = GnFont.Hint, Foreground = brush(GnToken.Text2), TextWrapping = TextWrapping.Wrap });
        }

        var body = new StackPanel { Spacing = 16, MinWidth = 340 };
        body.Children.Add(list);
        body.Children.Add(notes);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = theme,
            Title = "Create an app password",
            Content = body,
            PrimaryButtonText = "Done",
            SecondaryButtonText = "Open App passwords",
            DefaultButton = ContentDialogButton.Primary,
            Background = brush(GnToken.BgRaised),
            Foreground = brush(GnToken.Text),
        };
        foreach (var state in new[] { string.Empty, "PointerOver", "Pressed" })
        {
            dialog.Resources["AccentButtonBackground" + state] = brush(GnToken.Btn);
            dialog.Resources["AccentButtonBorderBrush" + state] = brush(GnToken.Btn);
            dialog.Resources["AccentButtonForeground" + state] = brush(GnToken.OnBtn);
        }

        dialog.SecondaryButtonClick += (_, args) =>
        {
            // The dialog stays up: the page opens next to it, as on the Mac.
            args.Cancel = true;
            OpenAppPasswordsPage();
        };
        _ = await dialog.ShowAsync();
    }
}
