using GNative.Core.Preferences;
using GNative.Desktop.Design;
using GNative.Desktop.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace GNative.App.Settings;

/// <summary>General: default mail app, taskbar and tray, sign-in codes, sending, keys, updates.</summary>
internal sealed class GeneralPane : PaneBase
{
    public GeneralPane(PaneContext context)
        : base(context)
    {
    }

    private AppPreferences App => Model.Preferences.App;

    public override UIElement Build()
    {
        var system = Model.Services.System;
        var reader = system.CurrentMailReader();
        var readerRow = Row(
            "Default email reader",
            RowOf(GnSpacing.S, Text(reader.Name, GnToken.Text2), SecondaryButton("Make Default…", system.OpenDefaultApps)),
            reader.IsGNative ? "Copera Mail opens mailto: links." : "Windows decides which app opens mailto: links. This opens Default apps.");

        RebuildHost? tray = null;
        tray = Region(() => Card(
            SwitchRow("Show unread badge on the taskbar icon", App.General.ShowDockBadge, on => Model.Edit(app => app with { General = app.General with { ShowDockBadge = on } })),
            SwitchRow("Show Copera Mail in the notification area", App.General.ShowMenuBarItem, on =>
            {
                Model.Edit(app => app with { General = app.General with { ShowMenuBarItem = on, ShowUnreadCountInMenuBar = on && app.General.ShowUnreadCountInMenuBar, HideDockIcon = on && app.General.HideDockIcon } });
                tray?.Rebuild();
            }),
            SwitchRow("Show the unread count next to the tray icon", App.General.ShowUnreadCountInMenuBar, on => Model.Edit(app => app with { General = app.General with { ShowUnreadCountInMenuBar = on } }), enabled: App.General.ShowMenuBarItem),
            SwitchRow("Hide the taskbar button", App.General.HideDockIcon, on => Model.Edit(app => app with { General = app.General with { HideDockIcon = on } }), "Only while the tray icon is shown.", enabled: App.General.ShowMenuBarItem)));

        RebuildHost? codes = null;
        codes = Region(() => Card(
            Row(
                "Show sign-in codes",
                Popup([("Banner", LoginCodeDisplay.Hud), ("Notification", LoginCodeDisplay.Notification)], App.General.LoginCodeDisplay, display =>
                {
                    Model.Edit(app => app with { General = app.General with { LoginCodeDisplay = display } });
                    codes?.Rebuild();
                }, "Show sign-in codes"),
                "A banner offers to copy the code of a new message; Notification leaves it to the message's notification."),
            Row("Banner position", Popup([.. Enum.GetValues<CodeHUDPosition>().Select(position => (position.Title(), position))], App.General.CodeHudPosition, position => Model.Edit(app => app with { General = app.General with { CodeHudPosition = position } }), "Banner position"), null, App.General.ShowLoginCodeHud),
            Row(
                "Distance from the screen edge",
                StyledSlider(CodeHUDPlacement.MinimumOffset, CodeHUDPlacement.MaximumOffset, 10, App.General.CodeHudOffset, value => Model.Edit(app => app with { General = app.General with { CodeHudOffset = value } }), "Distance from the screen edge"),
                null,
                App.General.ShowLoginCodeHud),
            SwitchRow("Copy the code automatically", App.General.CopyLoginCodeAutomatically, on => Model.Edit(app => app with { General = app.General with { CopyLoginCodeAutomatically = on } }), enabled: App.General.ShowLoginCodeHud),
            SwitchRow("Clear the clipboard after a minute", App.General.ClearClipboardAfterCode, on => Model.Edit(app => app with { General = app.General with { ClearClipboardAfterCode = on } }), "Only if the clipboard still holds the code.", enabled: App.General.ShowLoginCodeHud)));

        RebuildHost? from = null;
        from = Region(() =>
        {
            var rows = new List<UIElement>
            {
                Row("New messages are sent from", Popup([.. Enum.GetValues<ComposeFrom>().Select(value => (value.Title(), value))], App.General.ComposeFrom, value =>
                {
                    Model.Edit(app => app with { General = app.General with { ComposeFrom = value } });
                    from?.Rebuild();
                }, "New messages are sent from")),
            };
            if (App.General.ComposeFrom == ComposeFrom.Fixed)
            {
                rows.Add(Row("Address", Field("name@example.com", App.General.FixedComposeAddress ?? string.Empty, text => Model.Edit(app => app with { General = app.General with { FixedComposeAddress = text.Length == 0 ? null : text } }), width: 220)));
            }

            return Card([.. rows]);
        });

        var general = Card(
            readerRow,
            SwitchRow("Group messages into conversations", App.General.GroupIntoConversations, on => Model.Edit(app => app with { General = app.General with { GroupIntoConversations = on } })),
            PopupRow("When pressing Delete", App.General.DeleteKey, value => Model.Edit(app => app with { General = app.General with { DeleteKey = value } }), SettingsTitles.Title),
            SwitchRow("Play sound effects", App.General.PlaySoundEffects, on => Model.Edit(app => app with { General = app.General with { PlaySoundEffects = on } })),
            PopupRow("Software updates", App.General.SoftwareUpdates, value => Model.Edit(app => app with { General = app.General with { SoftwareUpdates = value } }), SettingsTitles.Title, "Latest also takes pre-releases."));

        return Stack(
            Group("General", general),
            Group("Taskbar and tray", tray.Root),
            Group("Sign-in codes", codes.Root, "The code is read on this PC and never leaves it."),
            Group("Sending", from.Root));
    }
}

/// <summary>Appearance: theme thumbnails, text size, density.</summary>
internal sealed class AppearancePane : PaneBase
{
    public AppearancePane(PaneContext context)
        : base(context)
    {
    }

    private RebuildHost? _themes;

    private AppearancePreferences Appearance => Model.Preferences.App.Appearance;

    public override UIElement Build()
    {
        _themes = Region(() =>
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = GnSpacing.M, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (var theme in Enum.GetValues<AppTheme>())
            {
                row.Children.Add(ThemeThumbnail(theme));
            }

            return PreviewPanel(row);
        });

        var size = Model.Preferences.App.Appearance.TextSize;
        var sample = Hint(TextSizeModel.Caption(size));
        var preview = new StackPanel { Spacing = 6 };
        var subject = Text("Quarterly planning notes", GnToken.Text, 15 * TextSizeModel.Scale(size), FontWeights.SemiBold);
        var body = Text("The agenda for Thursday is attached. Please add anything the team should see before we meet.", GnToken.Text2, 13 * TextSizeModel.Scale(size), wrap: true);
        preview.Children.Add(subject);
        preview.Children.Add(body);
        var slider = StyledSlider(0, TextSize.Steps - 1, 1, size.Step, value =>
        {
            var chosen = new TextSize((int)value);
            Model.Edit(app => app with { Appearance = app.Appearance with { TextSize = chosen } });
            sample.Text = TextSizeModel.Caption(chosen);
            subject.FontSize = 15 * TextSizeModel.Scale(chosen);
            body.FontSize = 13 * TextSizeModel.Scale(chosen);
        }, "Text size");
        slider.MinWidth = 220;
        var sizeCard = Card(
            Row("Text size", RowOf(GnSpacing.M, Text("A", GnToken.Text3, 11), slider, Text("A", GnToken.Text3, 17))),
            new Grid { Padding = new Thickness(GnSpacing.L), Children = { preview } });
        preview.Children.Add(sample);

        var density = Card(
            PopupRow("List density", Appearance.ListDensity, value => Model.Edit(app => app with { Appearance = app.Appearance with { ListDensity = value } }), SettingsTitles.Title),
            SwitchRow("Keep the sidebar dark", Appearance.KeepSidebarDark, on => Model.Edit(app => app with { Appearance = app.Appearance with { KeepSidebarDark = on } }), "The sidebar stays dark in the light theme."),
            SwitchRow("Use dark backgrounds for messages", Appearance.UseDarkBackgroundsForMessages, on => Model.Edit(app => app with { Appearance = app.Appearance with { UseDarkBackgroundsForMessages = on } }), "In the dark theme, mail is shown on a dark page where it can be."));

        return Stack(Group("Theme", _themes.Root), Group("Text", sizeCard), Group("List", density));
    }

    private Button ThemeThumbnail(AppTheme theme)
    {
        var selected = Appearance.Theme == theme;
        var light = theme == AppTheme.Light || (theme == AppTheme.System && Host.Theme == ElementTheme.Light);
        var split = theme == AppTheme.System;
        UIElement Mini(GnTheme palette) => MiniWindow(palette);
        var picture = new Grid { Width = 132, Height = 84 };
        if (split)
        {
            picture.Children.Add(Mini(GnTheme.Light));
            var dark = (FrameworkElement)Mini(GnTheme.Dark);
            dark.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(66, 0, 66, 84) };
            picture.Children.Add(dark);
        }
        else
        {
            picture.Children.Add(Mini(theme == AppTheme.Dark ? GnTheme.Dark : GnTheme.Light));
        }

        _ = light;
        var frame = new Border { Child = picture, CornerRadius = new CornerRadius(GnRadius.Row), BorderThickness = new Thickness(selected ? 2 : 1), BorderBrush = T.Brush(selected ? GnToken.AccP : GnToken.Border), Padding = new Thickness(0) };
        var label = Text(theme.Title(), selected ? GnToken.Text : GnToken.Text2, GnFont.Control, selected ? FontWeights.SemiBold : FontWeights.Normal);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var button = new Button
        {
            Content = Column(6, frame, label),
            Style = (Style)Application.Current.Resources["GnPlainButtonStyle"],
            Padding = new Thickness(4),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, selected ? theme.Title() + ", selected" : theme.Title());
        button.Click += (_, _) =>
        {
            Model.Edit(app => app with { Appearance = app.Appearance with { Theme = theme } });
            Host.ApplyTheme();
            _themes?.Rebuild();
        };
        return button;
    }

    /// <summary>A tiny window drawn in a fixed theme: rail, sidebar, list lines and a reader.</summary>
    private static Grid MiniWindow(GnTheme theme)
    {
        SolidColorBrush Fix(GnToken token) => ThemeBinder.Fixed(token, theme);
        var grid = new Grid { Background = Fix(GnToken.BgSurface) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var rail = new Border { Background = Fix(GnToken.BgRail) };
        var side = new Border { Background = Fix(GnToken.BgSide) };
        Grid.SetColumn(side, 1);
        var list = new StackPanel { Margin = new Thickness(5, 8, 5, 0), Spacing = 5 };
        for (var line = 0; line < 4; line++)
        {
            list.Children.Add(new Rectangle { Height = 4, RadiusX = 2, RadiusY = 2, Fill = Fix(line == 0 ? GnToken.Text2 : GnToken.BgHover) });
        }

        Grid.SetColumn(list, 2);
        var reader = new StackPanel { Margin = new Thickness(7, 10, 7, 0), Spacing = 5 };
        reader.Children.Add(new Rectangle { Height = 5, Width = 34, RadiusX = 2, RadiusY = 2, Fill = Fix(GnToken.Text), HorizontalAlignment = HorizontalAlignment.Left });
        for (var line = 0; line < 3; line++)
        {
            reader.Children.Add(new Rectangle { Height = 3, RadiusX = 1.5, RadiusY = 1.5, Fill = Fix(GnToken.Text3) });
        }

        Grid.SetColumn(reader, 3);
        grid.Children.Add(rail);
        grid.Children.Add(side);
        grid.Children.Add(list);
        grid.Children.Add(reader);
        return grid;
    }
}

/// <summary>List &amp; Swipes: swipe actions with a preview, what follows an action, counts, preview lines, favorites.</summary>
internal sealed class ListPane : PaneBase
{
    public ListPane(PaneContext context)
        : base(context)
    {
    }

    private ListPreferences List => Model.Preferences.App.List;

    public override UIElement Build()
    {
        RebuildHost? swipes = null;
        swipes = Region(() =>
        {
            Grid Slot(string title, SwipeKind kind, Func<ListPreferences, SwipeKind> read, Func<ListPreferences, SwipeKind, ListPreferences> write, int badge) =>
                Row(title, RowOf(GnSpacing.S, NumberBadge(badge), Popup([.. Enum.GetValues<SwipeKind>().Select(value => (value.Title(), value))], kind, value =>
                {
                    Model.Edit(app => app with { List = write(app.List, value) });
                    swipes?.Rebuild();
                }, title)));
            var card = Card(
                Slot("Left edge", List.LeftEdgeSwipe, list => list.LeftEdgeSwipe, (list, value) => list with { LeftEdgeSwipe = value }, 1),
                Slot("Left edge, long swipe", List.SecondaryLeftEdgeSwipe, list => list.SecondaryLeftEdgeSwipe, (list, value) => list with { SecondaryLeftEdgeSwipe = value }, 2),
                Slot("Right edge", List.RightEdgeSwipe, list => list.RightEdgeSwipe, (list, value) => list with { RightEdgeSwipe = value }, 3),
                Slot("Right edge, long swipe", List.SecondaryRightEdgeSwipe, list => list.SecondaryRightEdgeSwipe, (list, value) => list with { SecondaryRightEdgeSwipe = value }, 4));
            return Column(GnSpacing.M, SwipePreview(), card);
        });

        var after = Card(
            PopupRow("After an action, select", List.NextSelection, value => Model.Edit(app => app with { List = app.List with { NextSelection = value } }), SettingsTitles.Title, NextSelectionText.Help(List.NextSelection)),
            Row("Preview lines", Popup([.. Enumerable.Range(0, 5).Select(count => (count == 0 ? "None" : count.ToString(System.Globalization.CultureInfo.InvariantCulture), count))], List.ClampedPreviewLines, count => Model.Edit(app => app with { List = app.List with { PreviewLines = count } }), "Preview lines")));

        var counts = Card(
            SwitchRow("Show the count for Starred", List.ShowCountForStarred, on => Model.Edit(app => app with { List = app.List with { ShowCountForStarred = on } })),
            SwitchRow("Show the count for Drafts", List.ShowCountForDrafts, on => Model.Edit(app => app with { List = app.List with { ShowCountForDrafts = on } })),
            SwitchRow("Show the unread count for Spam", List.ShowUnreadCountForSpam, on => Model.Edit(app => app with { List = app.List with { ShowUnreadCountForSpam = on } })),
            SwitchRow("Show the More section", List.ShowMoreSections, on => Model.Edit(app => app with { List = app.List with { ShowMoreSections = on } }), "Categories, Important, Spam and the rest."));

        RebuildHost? favorites = null;
        favorites = Region(() =>
        {
            var rows = new List<UIElement>();
            foreach (var favorite in List.Favorites)
            {
                var captured = favorite;
                rows.Add(Row(favorite.Title(), IconButton("\uE711", "Remove from favorites", () =>
                {
                    Model.Edit(app => app with { List = app.List with { Favorites = [.. app.List.Favorites.Where(item => item != captured)] } });
                    favorites?.Rebuild();
                })));
            }

            rows.Add(Row("Favorites show at the top of the sidebar", SecondaryButton("Reset", () =>
            {
                Model.Edit(app => app with { List = app.List with { Favorites = FavoriteMailbox.Factory } });
                favorites?.Rebuild();
            })));
            return Card([.. rows]);
        });

        return Stack(Group("Swipes", swipes.Root, "Swipe a conversation sideways with two fingers on a touchpad or touch screen."), Group("Conversations", after), Group("Sidebar counts", counts), Group("Favorites", favorites.Root));
    }

    /// <summary>A mock conversation row with numbered badges at the four swipe edges.</summary>
    private Border SwipePreview()
    {
        var row = new Grid { Height = 64, ColumnSpacing = 0 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        UIElement Edge(SwipeKind kind, int badge, bool left, GnToken background)
        {
            var cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
            cell.Children.Add(Icon(kind.Glyph(), 14, GnToken.OnAcc));
            cell.Children.Add(NumberBadge(badge));
            return Surface(cell, background, 0, edge: false);
        }

        var middle = Surface(Column(3, Text("Lia Moreno", GnToken.Text, GnFont.Sender, FontWeights.SemiBold), Text("Weekend plans", GnToken.Text2), Hint("Are we still on for Saturday?")), GnToken.BgRaised, 0, edge: false, padding: new Thickness(12, 8, 12, 8));
        Grid.SetColumn((FrameworkElement)middle, 1);
        var left = Edge(List.LeftEdgeSwipe, 1, true, GnToken.AccP);
        var right = Edge(List.RightEdgeSwipe, 3, false, GnToken.Danger);
        Grid.SetColumn((FrameworkElement)right, 2);
        row.Children.Add(left);
        row.Children.Add(middle);
        row.Children.Add(right);
        row.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 4000, 64) };
        return PreviewPanel(new Border { Child = row, CornerRadius = new CornerRadius(GnRadius.Sheet) });
    }
}

/// <summary>Reading &amp; Privacy: conversation order, marking as read, remote content, a numbered preview.</summary>
internal sealed class ReadingPane : PaneBase
{
    public ReadingPane(PaneContext context)
        : base(context)
    {
    }

    private static readonly int[] DelayChoices = [1, 2, 3, 5, 10];

    private ReadingPreferences Reading => Model.Preferences.App.Reading;

    public override UIElement Build()
    {
        RebuildHost? read = null;
        read = Region(() =>
        {
            var rows = new List<UIElement>
            {
                Row("Mark messages as read", Popup([.. Enum.GetValues<MarkReadPolicy>().Select(value => (value.Title(), value))], Reading.MarkRead, value =>
                {
                    Model.Edit(app => app with { Reading = app.Reading with { MarkRead = value } });
                    read?.Rebuild();
                }, "Mark messages as read")),
            };
            if (Reading.MarkRead == MarkReadPolicy.AfterDelay)
            {
                rows.Add(Row("After", Popup([.. DelayChoices.Select(seconds => ($"{seconds} seconds", seconds))], Reading.MarkReadDelaySeconds, seconds => Model.Edit(app => app with { Reading = app.Reading with { MarkReadDelaySeconds = seconds } }), "Delay")));
            }

            return Card([.. rows]);
        });

        var order = Card(
            PopupRow("Conversation order", Reading.ConversationOrder, value => Model.Edit(app => app with { Reading = app.Reading with { ConversationOrder = value } }), SettingsTitles.Title),
            PopupRow("Open attachments in", Reading.OpenAttachmentsIn, value => Model.Edit(app => app with { Reading = app.Reading with { OpenAttachmentsIn = value } }), SettingsTitles.Title),
            PopupRow("Messages in the dark theme", Reading.MessageDarkMode, value => Model.Edit(app => app with { Reading = app.Reading with { MessageDarkMode = value } }), SettingsTitles.Title),
            SwitchRow("Show sender logos", Reading.ShowSenderLogos, on => Model.Edit(app => app with { Reading = app.Reading with { ShowSenderLogos = on } }), "Logos are fetched without sending your address."));

        var privacy = Card(
            SwitchRow("Block remote images", Reading.PreventRemoteImages, on => Model.Edit(app => app with { Reading = app.Reading with { PreventRemoteImages = on } }), "Images load only when you ask."),
            SwitchRow("Block trackers", Reading.PreventTracking, on => Model.Edit(app => app with { Reading = app.Reading with { PreventTracking = on } }), "Known tracking pixels and links are not loaded."),
            SwitchRow("Show the tracker count", Reading.ShowTrackerCount, on => Model.Edit(app => app with { Reading = app.Reading with { ShowTrackerCount = on } }), "A shield with the number blocked, in the message header."));

        return Stack(Group("Reading", Column(GnSpacing.M, read.Root, order)), Group("Privacy", Columns(privacy, PrivacyPreview())));
    }

    /// <summary>A message header with numbered markers that match the privacy rows.</summary>
    private Border PrivacyPreview()
    {
        var header = new StackPanel { Spacing = 8 };
        header.Children.Add(RowOf(GnSpacing.S, Text("Maya Ortega", GnToken.Text, GnFont.Sender, FontWeights.SemiBold), NumberBadge(3)));
        header.Children.Add(RowOf(GnSpacing.S, Icon("\uE72E", 12, GnToken.Text2), Text("3 trackers blocked", GnToken.Text2, GnFont.Hint), NumberBadge(2)));
        var picture = new Border { Height = 70, CornerRadius = new CornerRadius(GnRadius.Row), Background = T.Brush(GnToken.BgHover), Child = RowOf(GnSpacing.S, Icon("\uEB9F", 18, GnToken.Text3), Text("Remote image blocked", GnToken.Text3, GnFont.Hint), NumberBadge(1)) };
        ((FrameworkElement)picture.Child).HorizontalAlignment = HorizontalAlignment.Center;
        header.Children.Add(picture);
        return PreviewPanel(PreviewCard(header));
    }
}
