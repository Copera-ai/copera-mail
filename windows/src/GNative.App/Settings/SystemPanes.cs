using GNative.Core.Preferences;
using GNative.Desktop.Design;
using GNative.Desktop.Settings;
using GNative.Updates;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace GNative.App.Settings;

/// <summary>Notifications: master switch, banner action, sound, quiet hours, per-account rows.</summary>
internal sealed class NotificationsPane : PaneBase
{
    public NotificationsPane(PaneContext context)
        : base(context)
    {
    }

    private NotificationPreferences Notifications => Model.Preferences.App.Notifications;

    public override UIElement Build()
    {
        var system = Model.Services.System;
        RebuildHost? main = null;
        main = Region(() =>
        {
            var rows = new List<UIElement>
            {
                SwitchRow("Show banners for new mail", Notifications.Enabled, on =>
                {
                    Model.Edit(app => app with { Notifications = app.Notifications with { Enabled = on } });
                    main?.Rebuild();
                }),
            };
            if (Notifications.Enabled)
            {
                rows.Add(PopupRow("Banner button", Notifications.BannerAction, value =>
                {
                    Model.Edit(app => app with { Notifications = app.Notifications with { BannerAction = value } });
                    main?.Rebuild();
                }, SettingsTitles.Title));
                rows.Add(Row("Sound", RowOf(GnSpacing.S, SecondaryButton("Preview", system.PlayNewMailSound), Popup([.. Enum.GetValues<NotificationSound>().Select(value => (value.Title(), value))], Notifications.Sound, value => Model.Edit(app => app with { Notifications = app.Notifications with { Sound = value } }), "Sound"))));
            }

            rows.Add(Row("Windows notification settings", SecondaryButton("Open Settings…", system.OpenNotificationSettings), "Focus assist and per-app switches live in Windows."));
            return Column(GnSpacing.M, BannerPreview(), Card([.. rows]));
        });

        var accounts = new List<UIElement>();
        foreach (var account in Model.Accounts)
        {
            var current = Model.Preferences.Account(account.Id);
            accounts.Add(Row(account.Name, Popup([.. Enum.GetValues<NotifyScope>().Select(value => (value.Title(), value))], current.Notify, value => Model.EditAccount(account.Id, preferences => preferences with { Notify = value }), account.Name + " notifications"), account.Email));
        }

        return Stack(Group("Notifications", main.Root), Group("Accounts", accounts.Count == 0 ? Hint("No accounts yet.") : Card([.. accounts]), "Each account can also be tuned in its own page."));
    }

    private Border BannerPreview()
    {
        var action = Notifications.BannerAction;
        var banner = new Grid { ColumnSpacing = GnSpacing.M };
        banner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        banner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        banner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = Disc(Text("g", GnToken.OnAcc, 14, FontWeights.Bold), 30, GnToken.AccP);
        var texts = Column(2, Text("Lia Moreno", GnToken.Text, GnFont.Control, FontWeights.SemiBold), Text("Weekend plans", GnToken.Text2, GnFont.Hint), Text("Are we still on for Saturday?", GnToken.Text3, GnFont.Hint));
        Grid.SetColumn(texts, 1);
        var button = Surface(RowOf(6, Icon(action.Glyph(), 12, GnToken.Text), Text(action.ButtonTitle(), GnToken.Text, GnFont.Hint)), GnToken.BgHover, GnRadius.Control, edge: false, padding: new Thickness(10, 5, 10, 5));
        Grid.SetColumn(button, 2);
        banner.Children.Add(icon);
        banner.Children.Add(texts);
        banner.Children.Add(button);
        return PreviewPanel(PreviewCard(banner));
    }
}

/// <summary>AI: off or one of the providers, key or CLI status, model, effort, speed, instructions, "What leaves your PC".</summary>
internal sealed class AiPane : PaneBase
{
    private readonly AiPaneModel _ai;
    private RebuildHost? _body;

    public AiPane(PaneContext context)
        : base(context)
    {
        _ai = new AiPaneModel(context.Model);
    }

    public override UIElement Build()
    {
        _ai.PropertyChanged += (_, args) =>
        {
            // Typing a key changes the draft on every character: rebuilding then would drop the focus.
            if (args.PropertyName is not (nameof(AiPaneModel.KeyDraft) or nameof(AiPaneModel.CanSaveKey)))
            {
                _body?.Rebuild();
            }
        };
        _body = Region(BuildBody);
        _ = _ai.RefreshAsync();
        return _body.Root;
    }

    private UIElement BuildBody()
    {
        var choices = Popup([.. Enum.GetValues<AiChoice>().Select(choice => (choice.Title(), choice))], _ai.Choice, _ai.SetChoice, "AI provider", 220);
        var rows = new List<UIElement> { Row("AI features", choices, "Summaries, drafting help and rewriting. Off by default.") };
        if (_ai.Choice.UsesKey())
        {
            rows.Add(KeyRow());
            if (_ai.Choice == AiChoice.Compatible)
            {
                rows.Add(Row("Server address", Field("https://llm.example.com/v1", _ai.Preferences.CompatibleBaseUrl, text => Model.Edit(app => app with { Ai = app.Ai with { CompatibleBaseUrl = text } }), width: 260)));
            }
        }

        if (_ai.Choice.IsCli())
        {
            rows.Add(CliRow(CliTool.Claude));
            rows.Add(CliRow(CliTool.Codex));
        }

        if (_ai.ShowsModel)
        {
            rows.Add(Row("Model", Popup([.. _ai.Models.Select(option => (option.Title, option.Id))], _ai.Preferences.Model, id => Model.Edit(app => app with { Ai = app.Ai with { Model = id } }), "Model", 200)));
        }

        if (_ai.Choice != AiChoice.Off)
        {
            rows.Add(Row("Effort", Popup([.. _ai.EffortLevels.Select(level => (level.Title(), level))], _ai.Preferences.Effort, level => Model.Edit(app => app with { Ai = app.Ai with { Effort = level } }), "Effort")));
            rows.Add(PopupRow("Speed", _ai.Preferences.Speed, value => Model.Edit(app => app with { Ai = app.Ai with { Speed = value } }), SettingsTitles.Title));
            rows.Add(Row("Writing instructions", Field("e.g. short and friendly", _ai.Preferences.WritingInstructions, text => Model.Edit(app => app with { Ai = app.Ai with { WritingInstructions = text } }), width: 260)));
            rows.Add(Row("Connection", RowOf(GnSpacing.S, ConnectionText(), SecondaryButton("Test", () => _ = _ai.TestAsync()))));
        }

        var leaves = _ai.Choice == AiChoice.Off ? Hint("Nothing is sent anywhere while AI is off.") : (UIElement)Leaves();
        return Column(GnSpacing.Xl, Group("AI", Card([.. rows])), Group("What leaves your PC", leaves));
    }

    private Grid KeyRow()
    {
        var control = _ai.KeySaved
            ? RowOf(GnSpacing.S, Dot(GnToken.Ok), Text("Saved", GnToken.Text2), SecondaryButton("Remove", _ai.RemoveKey))
            : RowOf(GnSpacing.S, KeyField(), PrimaryButton("Save", () => _ = _ai.SaveKeyAsync()));
        return Row(_ai.KeyTitle, control, _ai.KeyHint);
    }

    private PasswordBox KeyField()
    {
        var box = new PasswordBox { Width = 220, PlaceholderText = "Paste key", MinHeight = 30 };
        var inset = T.Brush(GnToken.BgInset);
        foreach (var state in new[] { string.Empty, "PointerOver", "Focused" })
        {
            box.Resources["TextControlBackground" + state] = inset;
        }

        box.Resources["TextControlForeground"] = T.Brush(GnToken.Text);
        box.Resources["TextControlForegroundFocused"] = T.Brush(GnToken.Text);
        box.Resources["TextControlForegroundPointerOver"] = T.Brush(GnToken.Text);
        box.Resources["TextControlBorderBrush"] = T.Brush(GnToken.Border);
        box.PasswordChanged += (_, _) => _ai.KeyDraft = box.Password;
        return box;
    }

    private Grid CliRow(CliTool tool)
    {
        var info = _ai.Info(tool);
        var status = RowOf(GnSpacing.S, StatusDot(info?.State), Text(AiPaneModel.StatusText(info), GnToken.Text2));
        var locate = SecondaryButton("Locate…", () => _ = LocateAsync(tool));
        return Row(tool.Title(), RowOf(GnSpacing.S, status, locate));
    }

    private async Task LocateAsync(CliTool tool)
    {
        if (await Host.PickProgramAsync($"Locate {tool.Title()}") is { } path)
        {
            await _ai.LocateAsync(tool, path);
        }
    }

    private UIElement ConnectionText()
    {
        var result = _ai.Connection;
        return result.State switch
        {
            ConnectionState.Testing => Text("Testing…", GnToken.Text3),
            ConnectionState.Ok => RowOf(6, Dot(GnToken.Ok), Text($"Connected, {result.Model}, {result.Seconds:0.0} s", GnToken.Text2)),
            ConnectionState.Failed => RowOf(6, Dot(GnToken.Danger), Text(result.Message, GnToken.Danger)),
            _ => Text(string.Empty),
        };
    }

    /// <summary>The path of a request: the message, the model of your choice, and nothing else.</summary>
    private Grid Leaves()
    {
        var grid = new Grid { ColumnSpacing = 10 };
        for (var column = 0; column < 5; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = column % 2 == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        }

        UIElement Node(string glyph, string title, string line)
        {
            var node = Column(4, Icon(glyph, 18, GnToken.Text2), Text(title, GnToken.Text, GnFont.Control, FontWeights.Medium), Hint(line));
            return Surface(node, GnToken.BgRaised, GnRadius.Row, padding: new Thickness(GnSpacing.M));
        }

        var pieces = new[]
        {
            Node("\uE715", "This PC", "Your mail stays here."),
            Icon("\uE72A", 12, GnToken.Text3),
            Node("\uE71B", "Only what you ask", "The message or draft for one request."),
            Icon("\uE72A", 12, GnToken.Text3),
            Node("\uE774", _ai.Choice.Title(), _ai.Choice.Destination()),
        };
        for (var index = 0; index < pieces.Length; index++)
        {
            ((FrameworkElement)pieces[index]).VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn((FrameworkElement)pieces[index], index);
            grid.Children.Add(pieces[index]);
        }

        return grid;
    }
}

/// <summary>Shortcuts: the set, a keyboard preview, and the list with Windows strokes.</summary>
internal sealed class ShortcutsPane : PaneBase
{
    private readonly ShortcutsPaneModel _shortcuts;

    public ShortcutsPane(PaneContext context)
        : base(context)
    {
        _shortcuts = new ShortcutsPaneModel(context.Model);
    }

    public override UIElement Build()
    {
        RebuildHost? body = null;
        body = Region(() => Column(GnSpacing.Xl, Group(null, BuildSet(), "Windows uses Ctrl where the Mac uses Command, and Alt for Option."), Group("Keyboard", KeyboardPreview()), Group("Commands", CommandList())));
        return body.Root;

        UIElement BuildSet() => Segmented([.. Enum.GetValues<ShortcutSet>().Select(set => (set.Title(), set))], _shortcuts.Set, set =>
        {
            _shortcuts.Choose(set);
            body?.Rebuild();
        });
    }

    private Border KeyboardPreview()
    {
        var used = _shortcuts.SingleKeys;
        var panel = new StackPanel { Spacing = 6 };
        foreach (var row in ShortcutsPaneModel.Rows)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var key in row)
            {
                var on = used.Contains(key.ToString());
                var cap = Surface(Text(key.ToString(), on ? GnToken.OnAcc : GnToken.Text3, GnFont.Control, FontWeights.Medium), on ? GnToken.AccP : GnToken.BgRaised, GnRadius.Control, edge: !on, padding: new Thickness(0));
                cap.Width = 34;
                cap.Height = 34;
                ((FrameworkElement)cap.Child).HorizontalAlignment = HorizontalAlignment.Center;
                line.Children.Add(cap);
            }

            panel.Children.Add(line);
        }

        return PreviewPanel(panel);
    }

    private Border CommandList()
    {
        var rows = new List<UIElement>();
        foreach (var binding in _shortcuts.Listed)
        {
            var chips = RowOf(4, [.. WindowsKeys.Chips(binding).Select(KeyChip)]);
            rows.Add(Row(binding.Command.SettingsTitle ?? string.Empty, chips));
        }

        return Card([.. rows]);
    }
}

/// <summary>Advanced: the cache bar, maintenance, troubleshooting and updates.</summary>
internal sealed class AdvancedPane : PaneBase
{
    private readonly AdvancedPaneModel _advanced;

    public AdvancedPane(PaneContext context)
        : base(context)
    {
        _advanced = new AdvancedPaneModel(context.Model);
    }

    private AdvancedPreferences Advanced => Model.Preferences.App.Advanced;

    public override UIElement Build()
    {
        var dynamic = Region(BuildDynamic);
        _advanced.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AdvancedPaneModel.Confirm))
            {
                if (_advanced.Confirm is not null)
                {
                    _ = ConfirmAsync();
                }

                return;
            }

            dynamic.Rebuild();
        };
        _ = _advanced.LoadAsync();
        var behaviour = Card(
            SwitchRow("Verbose logging", Advanced.VerboseLogging, on => Model.Edit(app => app with { Advanced = app.Advanced with { VerboseLogging = on } }), "Logs stay on this PC. No message text is written."),
            SwitchRow("Snooze on this PC", Advanced.ClientSideSnoozing, on => Model.Edit(app => app with { Advanced = app.Advanced with { ClientSideSnoozing = on } }), "Snoozed conversations come back only while Copera Mail runs."),
            SwitchRow("Adaptive cache management", Advanced.AdaptiveCacheManagement, on => Model.Edit(app => app with { Advanced = app.Advanced with { AdaptiveCacheManagement = on } })),
            SwitchRow("Download mail in the background", Advanced.DownloadInBackground, on => Model.Edit(app => app with { Advanced = app.Advanced with { DownloadInBackground = on } })));
        return Stack(Group("Behaviour", behaviour), dynamic.Root);
    }

    private UIElement BuildDynamic()
    {
        var parts = new List<UIElement> { Group("Cache", CacheCard()) };
        var troubleshooting = Card(
            Row("Retry failed actions", SecondaryButton("Retry", () => _ = _advanced.RetryFailedActionsAsync()), "Sends again what could not reach Gmail."),
            Row("Test notifications", SecondaryButton("Send Test", () => _ = _advanced.TestPushAsync()), "Posts a test notification on this PC."));
        parts.Add(Group("Troubleshooting", troubleshooting, _advanced.Done));
        if (_advanced.HasUpdates)
        {
            parts.Add(Group("Updates", Card(Row("Copera Mail " + Model.Version, SecondaryButton("Check for Updates", () => _ = _advanced.CheckForUpdatesAsync()), _advanced.UpdateLine))));
        }

        return Column(GnSpacing.Xl, [.. parts]);
    }

    private Border CacheCard()
    {
        var bar = new Grid { Height = 14, CornerRadius = new CornerRadius(7), ColumnSpacing = 2 };
        var legend = new StackPanel { Spacing = 6 };
        var index = 0;
        foreach (var slice in _advanced.Slices)
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(slice.Share, 0.02), GridUnitType.Star) });
            var piece = new Rectangle { Fill = T.Tint(slice.Tint) };
            Grid.SetColumn(piece, index++);
            bar.Children.Add(piece);
            legend.Children.Add(RowOf(GnSpacing.S, Dot(() => slice.Tint), Text(slice.Account.Name), Text(ByteText.Text(slice.Bytes), GnToken.Text3)));
        }

        var content = Column(GnSpacing.M, Text("Mail stored on this PC: " + _advanced.TotalText, GnToken.Text2), bar, legend);
        content.Margin = new Thickness(GnSpacing.L);
        return Card(
            content,
            Row("Reset the cache", DangerButton("Reset Cache…", () => _advanced.Confirm = Maintenance.ResetCache), "Mail is downloaded again. Nothing is deleted from Google."),
            Row("Reset favorites", SecondaryButton("Reset Favorites…", () => _advanced.Confirm = Maintenance.ResetFavorites)));
    }

    private async Task ConfirmAsync()
    {
        var dialog = Dialog(_advanced.ConfirmTitle, Text(_advanced.ConfirmMessage, GnToken.Text2, wrap: true), _advanced.ConfirmButton);
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            await _advanced.PerformResetAsync();
        }
        else
        {
            _advanced.Confirm = null;
        }
    }
}
