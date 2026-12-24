using System.ComponentModel;
using GNative.App.Settings;
using GNative.App.Theming;
using GNative.Core.Model;
using GNative.Desktop.Composer;
using GNative.Desktop.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace GNative.App.Composer;

/// <summary>How the composer reaches the rest of the app (the shell wires these).</summary>
internal sealed class ComposerHostActions
{
    public Action OpenAiSettings { get; init; } = static () => { };

    public Func<AccountTint> TintOf { get; init; } = static () => new AccountTint("#5AA2FF", "#1F6FE0");

    /// <summary>Closes the window that holds the composer; null in the right-hand panel.</summary>
    public Action? CloseWindow { get; init; }

    public IContactSuggesting? Contacts { get; init; }
}

/// <summary>
/// One message being written, as the right-hand panel and as the content of its own window (<see cref="ComposerHostActions.CloseWindow"/>
/// tells them apart). Native controls around the web editor: recipients, subject, format bar, AI bar, attachments, signature, templates,
/// Send Later and Send. Everything it changes goes through <see cref="ComposerModel"/> and <see cref="ComposerSession"/>.
/// </summary>
internal sealed class ComposerView : Grid
{
    private const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";

    private readonly ComposerHub _hub;
    private readonly ComposerModel _model;
    private readonly ComposerSession _session;
    private readonly ComposerHostActions _actions;
    private readonly ThemeBinder _theme;
    private readonly ComposerEditorView _editor;
    private readonly List<RecipientLine> _lines = [];
    private readonly StackPanel _recipients = new();
    private readonly TextBox _subject = new();
    private readonly StackPanel _formatBar = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly StackPanel _attachments = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly StackPanel _footer = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly TextBlock _status = new();
    private readonly Button _from = new();
    private readonly Button _send = new();
    private readonly ComposerAiBar _aiBar;
    private bool _refreshing;

    public ComposerView(ComposerHub hub, ComposerModel model, ComposerSession session, ComposerEditorView editor, ComposerHostActions actions, ThemeBinder theme)
    {
        _hub = hub;
        _model = model;
        _session = session;
        _editor = editor;
        _actions = actions;
        _theme = theme;
        _aiBar = new ComposerAiBar(session, theme, actions.OpenAiSettings);
        Padding = new Thickness(GnSpacing.L);
        RowSpacing = 4;
        for (var i = 0; i < 6; i++)
        {
            RowDefinitions.Add(new RowDefinition { Height = i == 3 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        }

        Build();
        model.PropertyChanged += OnChanged;
        session.PropertyChanged += OnChanged;
        AllowDrop = true;
        DragOver += (_, args) => args.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        Drop += async (_, args) =>
        {
            if (args.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
            {
                var items = await args.DataView.GetStorageItemsAsync();
                session.Attach(items.OfType<Windows.Storage.StorageFile>().Select(file => file.Path));
            }
        };
        KeyDown += OnKeyDown;
        editor.Controller.KeyForwarded += key => OnForwarded(key);
        Loaded += (_, _) => session.Start();
        ActualThemeChanged += (_, _) => Refresh();
        Refresh();
    }

    public ComposerModel Model => _model;

    public ComposerSession Session => _session;

    public ComposerEditorView Editor => _editor;

    // MARK: Layout

    private void Build()
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _from.Background = null;
        _from.BorderThickness = new Thickness(0);
        _from.Padding = new Thickness(0, 4, 8, 4);
        _from.Click += (_, _) => ShowFromMenu();
        AutomationProperties.SetName(_from, "Send from");
        SetColumn(_from, 0);
        header.Children.Add(_from);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        if (_actions.CloseWindow is null)
        {
            tools.Children.Add(IconButton("\uE8A7", "Pop out", () => _hub.PopOut(_model)));
        }

        tools.Children.Add(IconButton("\uE74D", "Discard draft", () => _hub.Discard(_model)));
        if (_actions.CloseWindow is null)
        {
            tools.Children.Add(IconButton("\uE711", "Close", () => _hub.ClosePanel(discard: false)));
        }

        SetColumn(tools, 1);
        header.Children.Add(tools);
        Add(header, 0);

        _lines.Add(new RecipientLine(_model, RecipientField.To, "To", _actions.Contacts, _theme));
        _lines.Add(new RecipientLine(_model, RecipientField.Cc, "Cc", _actions.Contacts, _theme));
        _lines.Add(new RecipientLine(_model, RecipientField.Bcc, "Bcc", _actions.Contacts, _theme));
        foreach (var line in _lines)
        {
            _recipients.Children.Add(line);
        }

        _subject.PlaceholderText = "Subject";
        _subject.BorderThickness = new Thickness(0, 0, 0, 1);
        _subject.Background = null;
        _subject.FontSize = GnFont.Control;
        _subject.Foreground = _theme.Brush(GnToken.Text);
        _subject.BorderBrush = _theme.Brush(GnToken.Border);
        _subject.TextChanged += (_, _) =>
        {
            if (!_refreshing)
            {
                _model.Subject = _subject.Text;
            }
        };
        AutomationProperties.SetName(_subject, "Subject");
        var top = new StackPanel();
        top.Children.Add(_recipients);
        top.Children.Add(_subject);
        Add(top, 1);

        Add(_aiBar, 2);

        var editorHost = new Border { Child = _editor, MinHeight = 160 };
        Add(editorHost, 3);
        Add(_attachments, 4);

        var bottom = new StackPanel { Spacing = 6 };
        BuildFormatBar();
        bottom.Children.Add(_formatBar);
        bottom.Children.Add(BuildFooter());
        Add(bottom, 5);
    }

    private void Add(UIElement element, int row)
    {
        SetRow((FrameworkElement)element, row);
        Children.Add(element);
    }

    private void BuildFormatBar()
    {
        void Format(string glyph, string label, EditorCommand command, Func<bool> active)
        {
            var button = IconButton(glyph, label, () => _session.Editor.Exec(command));
            button.Tag = active;
            _formatBar.Children.Add(button);
        }

        Format("\uE8DD", "Bold (Ctrl+B)", EditorCommand.Bold, () => _session.Format.Bold);
        Format("\uE8DB", "Italic (Ctrl+I)", EditorCommand.Italic, () => _session.Format.Italic);
        Format("\uE8DC", "Underline (Ctrl+U)", EditorCommand.Underline, () => _session.Format.Underline);
        Format("\uEDE0", "Strikethrough", EditorCommand.Strike, () => _session.Format.Strike);
        Format("\uE8FD", "Bulleted list", EditorCommand.Ul, () => _session.Format.UnorderedList);
        Format("\uE9D5", "Numbered list", EditorCommand.Ol, () => _session.Format.OrderedList);
        var link = IconButton("\uE71B", "Add link (Ctrl+K)", async () => await AddLinkAsync());
        link.Tag = (Func<bool>)(() => _session.Format.Link is not null);
        _formatBar.Children.Add(link);
        _formatBar.Children.Add(IconButton("\uE894", "Clear formatting", () => _session.Editor.Exec(EditorCommand.RemoveFormat)));
    }

    private StackPanel BuildFooter()
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _footer.Children.Add(IconButton("\uE723", "Attach files", async () => await _session.ChooseFilesAsync()));
        _footer.Children.Add(IconButton("\uEB9F", "Insert image", async () => await _session.ChooseImageAsync()));
        var templates = IconButton("\uE8A5", "Insert template", () => { });
        templates.Flyout = TemplatesFlyout();
        _footer.Children.Add(templates);
        var signature = IconButton("\uE70F", "Signature", () => { });
        signature.Flyout = SignatureFlyout();
        _footer.Children.Add(signature);
        var ai = IconButton("\uE945", "Draft with AI (Ctrl+J)", () => _session.OpenAiBar());
        _footer.Children.Add(ai);
        _status.FontSize = GnFont.Hint;
        _status.Foreground = _theme.Brush(GnToken.Text3);
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Margin = new Thickness(8, 0, 0, 0);
        _footer.Children.Add(_status);
        SetColumn(_footer, 0);
        row.Children.Add(_footer);

        var sendRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        _send.Padding = new Thickness(14, 6, 14, 6);
        _send.CornerRadius = new CornerRadius(GnRadius.Control);
        _send.Background = _theme.Brush(GnToken.Btn);
        _send.Foreground = _theme.Brush(GnToken.OnBtn);
        _send.Click += async (_, _) => await SendAsync();
        var later = IconButton("\uE70D", "Send later", () => { });
        later.Flyout = SendLaterFlyout();
        sendRow.Children.Add(_send);
        sendRow.Children.Add(later);
        SetColumn(sendRow, 1);
        row.Children.Add(sendRow);
        var holder = new StackPanel();
        holder.Children.Add(row);
        return holder;
    }

    // MARK: Behaviour

    private async Task SendAsync()
    {
        if (_model.Warnings.Count > 0 && _model.CanSend && !await ConfirmWarningsAsync())
        {
            return;
        }

        await _hub.SendAsync(_model, _actions.CloseWindow);
    }

    private async Task<bool> ConfirmWarningsAsync()
    {
        var text = _model.Warnings.Contains(SendWarning.EmptySubject) && _model.Warnings.Contains(SendWarning.EmptyBody)
            ? "This message has no subject and no text."
            : _model.Warnings.Contains(SendWarning.EmptySubject) ? "This message has no subject." : "This message has no text.";
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Send anyway?",
            Content = text,
            PrimaryButtonText = "Send",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task AddLinkAsync()
    {
        var box = new TextBox { Text = _session.Format.Link ?? "https://", Width = 320 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Add Link",
            Content = box,
            PrimaryButtonText = "Add",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var address = box.Text.Trim();
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto")
        {
            _session.Editor.Exec(EditorCommand.Link, address);
        }
    }

    private void ShowFromMenu()
    {
        var flyout = new MenuFlyout();
        foreach (var sender in _model.Senders)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = $"{sender.Name} <{sender.Email}>",
                IsChecked = sender.Id == _model.From.Id,
            };
            var chosen = sender;
            item.Click += (_, _) =>
            {
                _model.From = chosen;
                _session.SyncSignature();
            };
            flyout.Items.Add(item);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());
        var other = new MenuFlyoutItem { Text = "Other address…" };
        other.Click += async (_, _) => await OtherAddressAsync();
        flyout.Items.Add(other);
        flyout.ShowAt(_from);
    }

    private async Task OtherAddressAsync()
    {
        var box = new TextBox { PlaceholderText = "name@example.com", Width = 280 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Send from another address",
            Content = box,
            PrimaryButtonText = "Use Address",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (!_model.UseOtherAddress(box.Text))
            {
                args.Cancel = true;
                dialog.Title = "That is not a valid address.";
            }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            _session.SyncSignature();
        }
    }

    private MenuFlyout TemplatesFlyout()
    {
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            if (_model.Templates.Count == 0)
            {
                flyout.Items.Add(new MenuFlyoutItem { Text = "No templates yet. Add them in Settings, Templates.", IsEnabled = false });
            }

            foreach (var template in _model.Templates)
            {
                var item = new MenuFlyoutItem { Text = template.Subject is { } subject ? $"{template.Name}  {subject}" : template.Name };
                var chosen = template;
                item.Click += (_, _) => _session.Insert(chosen);
                flyout.Items.Add(item);
            }
        };
        return flyout;
    }

    private MenuFlyout SignatureFlyout()
    {
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            foreach (var signature in _model.AvailableSignatures)
            {
                var item = new ToggleMenuFlyoutItem { Text = signature.Name, IsChecked = signature.Id == _model.SelectedSignatureId };
                var chosen = signature;
                item.Click += (_, _) =>
                {
                    _model.ChooseSignature(chosen.Id);
                    _session.SyncSignature();
                };
                flyout.Items.Add(item);
            }

            var none = new ToggleMenuFlyoutItem { Text = "None", IsChecked = _model.SelectedSignatureId is null };
            none.Click += (_, _) =>
            {
                _model.ChooseSignature(null);
                _session.SyncSignature();
            };
            flyout.Items.Add(none);
        };
        return flyout;
    }

    private MenuFlyout SendLaterFlyout()
    {
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            flyout.Items.Add(new MenuFlyoutItem { Text = "Send Later", IsEnabled = false });
            foreach (var preset in _model.SendLaterPresets)
            {
                var item = new MenuFlyoutItem { Text = $"{preset.Title}   {ComposerHub.DayText(preset.Date, _model.Zone)}" };
                var chosen = preset;
                item.Click += (_, _) => _model.SetSchedule(chosen.Date);
                flyout.Items.Add(item);
            }

            flyout.Items.Add(new MenuFlyoutSeparator());
            var custom = new MenuFlyoutItem { Text = "Pick date & time…" };
            custom.Click += async (_, _) => await PickDateAsync();
            flyout.Items.Add(custom);
            if (_model.Schedule is not null)
            {
                var now = new MenuFlyoutItem { Text = "Send now instead" };
                now.Click += (_, _) => _model.SetSchedule(null);
                flyout.Items.Add(now);
            }
        };
        return flyout;
    }

    private async Task PickDateAsync()
    {
        var local = TimeZoneInfo.ConvertTime(_model.Now.AddDays(1), _model.Zone);
        var date = new CalendarDatePicker { Date = new DateTimeOffset(local.Date, local.Offset), MinDate = _model.Now };
        var time = new TimePicker { Time = new TimeSpan(8, 0, 0), ClockIdentifier = "24HourClock" };
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(date);
        content.Children.Add(time);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Pick date & time",
            Content = content,
            PrimaryButtonText = "Schedule",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || date.Date is not { } picked)
        {
            return;
        }

        var wall = picked.Date + time.Time;
        var offset = _model.Zone.GetUtcOffset(wall);
        try
        {
            _model.SetSchedule(new DateTimeOffset(wall, offset));
        }
        catch (ScheduleTooSoonException)
        {
            // The time is closer than a minute: the dialog's own minimum keeps it from happening in practice.
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (ctrl && args.Key == VirtualKey.Enter)
        {
            args.Handled = true;
            _ = SendAsync();
        }
        else if (ctrl && shift && args.Key == VirtualKey.D)
        {
            args.Handled = true;
            _hub.Discard(_model);
        }
        else if (ctrl && args.Key == VirtualKey.J)
        {
            args.Handled = true;
            _session.OpenAiBar();
        }
    }

    private void OnForwarded(GNative.Desktop.Reader.ForwardedKey key)
    {
        if (key.Ctrl && key.Key == "Enter")
        {
            _ = SendAsync();
        }
        else if (key.Ctrl && key.Shift && key.Key.Equals("d", StringComparison.OrdinalIgnoreCase))
        {
            _hub.Discard(_model);
        }
        else if (key.Ctrl && key.Key.Equals("k", StringComparison.OrdinalIgnoreCase))
        {
            _ = AddLinkAsync();
        }
    }

    // MARK: Refresh

    private void OnChanged(object? sender, PropertyChangedEventArgs args) => DispatcherQueue.TryEnqueue(Refresh);

    private void Refresh()
    {
        _refreshing = true;
        try
        {
            foreach (var line in _lines)
            {
                line.Render();
            }

            _lines[1].Visibility = _model.ShowsCc || _model.Cc.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _lines[2].Visibility = _model.ShowsBcc || _model.Bcc.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_subject.Text != _model.Subject)
            {
                _subject.Text = _model.Subject;
            }

            var dot = new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = ThemeBinder.Fixed(_actions.TintOf(), _theme.Theme),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var from = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            from.Children.Add(dot);
            from.Children.Add(new TextBlock
            {
                Text = $"From {_model.From.Name} <{_model.From.Email}>",
                FontSize = GnFont.Control,
                Foreground = _theme.Brush(GnToken.Text2),
            });
            _from.Content = from;
            _status.Text = _model.IsAiWriting ? "AI is writing…" : _model.DraftStatusText();
            _send.Content = _model.IsSending ? "Sending…" : _model.Schedule is { } when
                ? $"Schedule {ComposerHub.DayText(when, _model.Zone)}"
                : "Send";
            _send.IsEnabled = _model.CanSend || _model.Blocker is SendBlocker.NoRecipients or SendBlocker.InvalidAddress;
            ToolTipService.SetToolTip(_send, _model.SendTitle + " (Ctrl+Enter)");
            _formatBar.Visibility = _session.ShowsFormatBar ? Visibility.Visible : Visibility.Collapsed;
            foreach (var child in _formatBar.Children.OfType<Button>())
            {
                if (child.Tag is Func<bool> active)
                {
                    child.Background = active() ? _theme.Brush(GnToken.BgHover) : null;
                }
            }

            RenderAttachments();
            _aiBar.Render();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void RenderAttachments()
    {
        _attachments.Children.Clear();
        foreach (var attachment in _model.Attachments)
        {
            var label = new TextBlock { Text = $"{attachment.Filename}  {attachment.SizeText}", FontSize = GnFont.Hint, Foreground = _theme.Brush(GnToken.Text) };
            var remove = IconButton("\uE711", "Remove " + attachment.Filename, () => _session.Remove(attachment));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            row.Children.Add(new FontIcon { Glyph = "\uE723", FontSize = 11, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(IconFont), Foreground = _theme.Brush(GnToken.Text3) });
            row.Children.Add(label);
            row.Children.Add(remove);
            _attachments.Children.Add(new Border
            {
                Child = row,
                Padding = new Thickness(8, 2, 2, 2),
                CornerRadius = new CornerRadius(GnRadius.Chip + 4),
                Background = _theme.Brush(GnToken.BgInset),
            });
        }
    }

    private Button IconButton(string glyph, string label, Action click)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 13, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(IconFont), Foreground = _theme.Brush(GnToken.Text2) },
            Padding = new Thickness(8, 6, 8, 6),
            Background = null,
            BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        button.Click += (_, _) => click();
        return button;
    }

    private Button IconButton(string glyph, string label, Func<Task> click)
    {
        var button = IconButton(glyph, label, () => { });
        button.Click += async (_, _) => await click();
        return button;
    }
}
