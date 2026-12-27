using GNative.Desktop.Design;
using GNative.Desktop.Updates;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using GNative.App.Theming;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace GNative.App;

/// <summary>SW-88: the update window over the main window, and the pulse of the "Restart to update" rail item.</summary>
public sealed partial class MainWindow
{
    private static readonly TimeSpan PromptRetry = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PulseBeat = TimeSpan.FromMilliseconds(700);

    private DispatcherQueueTimer? _promptTimer;
    private DispatcherQueueTimer? _pulseTimer;
    private bool _updateDialogOpen;

    private void StartUpdatePrompts()
    {
        var updates = ViewModel.Updates;
        // A composer with text that is not worth losing: composers are only there in the live app.
        updates.IsComposing = () => _hub?.Open.Any(model => !model.IsBlank) == true;
        updates.PromptRequested += (_, prompt) => _ = ShowUpdateDialogAsync(prompt);
        updates.PropertyChanged += (_, _) => Pulse();

        // The window waits for the composers: asking again every few seconds is cheap and needs no hook into the composer.
        _promptTimer = DispatcherQueue.CreateTimer();
        _promptTimer.Interval = PromptRetry;
        _promptTimer.Tick += (_, _) => updates.TryPrompt();
        _promptTimer.Start();

        _pulseTimer = DispatcherQueue.CreateTimer();
        _pulseTimer.Interval = UpdatesModel.PulseInterval;
        _pulseTimer.Tick += (_, _) => Pulse();
        _pulseTimer.Start();

        // An update an earlier run downloaded is ready at once.
        updates.TryPrompt();
        Pulse();
    }

    /// <summary>The glow ring of the rail item beats a few times. Nothing moves when Windows has animations off.</summary>
    private void Pulse()
    {
        if (!ViewModel.Updates.IsReady || !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            return;
        }

        var beat = new DoubleAnimation
        {
            From = 0,
            To = 0.9,
            Duration = PulseBeat,
            AutoReverse = true,
            RepeatBehavior = new RepeatBehavior(UpdatesModel.PulseCount),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(beat, UpdateGlow);
        Storyboard.SetTargetProperty(beat, "Opacity");
        var storyboard = new Storyboard();
        storyboard.Children.Add(beat);
        storyboard.Begin();
    }

    private async Task ShowUpdateDialogAsync(UpdatePrompt prompt)
    {
        if (_updateDialogOpen || Root.XamlRoot is null)
        {
            ViewModel.Updates.Defer(prompt.Version);
            return;
        }

        var theme = Root.ActualTheme;
        var dialog = BuildUpdateDialog(prompt, theme);
        _updateDialogOpen = true;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                _ = ViewModel.Updates.RestartAsync();
            }
        }
        catch (InvalidOperationException)
        {
            // Another dialog is open: ask again later.
            ViewModel.Updates.Defer(prompt.Version);
        }
        finally
        {
            _updateDialogOpen = false;
        }
    }

    private ContentDialog BuildUpdateDialog(UpdatePrompt prompt, ElementTheme theme)
    {
        SolidColorBrush Brush(GnToken token) => ThemeResources.Brush(token, theme);
        var body = new StackPanel { Spacing = 14, Width = 400 };
        body.Children.Add(new TextBlock
        {
            Text = prompt.Summary,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush(GnToken.Text2),
        });
        if (prompt.HasNotes)
        {
            body.Children.Add(new TextBlock
            {
                Text = prompt.NotesHeading,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brush(GnToken.Text),
            });
            var notes = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 12, 0) };
            foreach (var block in prompt.Notes)
            {
                notes.Children.Add(NoteBlock(block, Brush));
            }

            body.Children.Add(new ScrollViewer
            {
                MaxHeight = 260,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = notes,
            });
        }

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = theme,
            Title = prompt.Title,
            Content = body,
            PrimaryButtonText = prompt.RestartText,
            CloseButtonText = prompt.LaterText,
            DefaultButton = ContentDialogButton.Primary,
            Background = Brush(GnToken.BgRaised),
            Foreground = Brush(GnToken.Text),
        };
        foreach (var state in new[] { string.Empty, "PointerOver", "Pressed" })
        {
            dialog.Resources["AccentButtonBackground" + state] = Brush(GnToken.Btn);
            dialog.Resources["AccentButtonBorderBrush" + state] = Brush(GnToken.Btn);
            dialog.Resources["AccentButtonForeground" + state] = Brush(GnToken.OnBtn);
        }

        AutomationProperties.SetName(dialog, prompt.Title);
        return dialog;
    }

    /// <summary>Every run goes in as plain text: nothing from the notes is ever read as markup.</summary>
    private static UIElement NoteBlock(ReleaseNoteBlock block, Func<GnToken, SolidColorBrush> brush)
    {
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            Foreground = brush(GnToken.Text),
            IsTextSelectionEnabled = true,
        };
        foreach (var part in block.Runs)
        {
            text.Inlines.Add(new Run { Text = part.Text, FontWeight = part.Bold ? FontWeights.SemiBold : FontWeights.Normal });
        }

        if (block.Kind != ReleaseNoteKind.Bullet)
        {
            return text;
        }

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock { Text = "\u2022", FontSize = 13, Foreground = brush(GnToken.Text2) });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }
}
