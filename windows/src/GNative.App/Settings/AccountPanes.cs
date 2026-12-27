using GNative.App.Onboarding;
using GNative.App.Shell;
using GNative.Core.Accounts;
using GNative.Core.Model;
using GNative.Desktop.Services;
using GNative.Core.Preferences;
using GNative.Desktop.Design;
using GNative.Desktop.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace GNative.App.Settings;

/// <summary>An account's page: description, app password, thread colour, where it shows, notifications, signatures.</summary>
internal sealed class AccountPane : PaneBase
{
    private readonly AccountPageModel _page;
    private RebuildHost? _colour;
    private RebuildHost? _signatures;
    private RebuildHost? _signIn;
    private RebuildHost? _aliases;
    private RebuildHost? _mailbox;
    private AccountMailboxModel? _mailboxModel;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _clock;
    private readonly AppServices? _services;
    private IReadOnlyList<EmailAddress> _aliasList = [];
    private string _aliasAddress = string.Empty;
    private string _aliasName = string.Empty;
    private string? _aliasProblem;
    private bool _aliasSaving;
    private bool _showsPasswordForm;
    private string _newPassword = string.Empty;

    public AccountPane(PaneContext context, GNative.Desktop.Mail.RailAccount account)
        : base(context)
    {
        _page = new AccountPageModel(context.Model, account);
        _services = context.Services;
    }

    private GNative.Desktop.Mail.RailAccount Account => _page.Account;

    public override UIElement Build()
    {
        var parts = new List<UIElement> { Header() };
        _page.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(AccountPageModel.Updating) or nameof(AccountPageModel.Problem))
            {
                _signIn?.Rebuild();
            }
        };
        _signIn = Region(SignInSection);
        parts.Add(_signIn.Root);
        _mailbox = Region(MailboxCard);
        parts.Add(Group("Mailbox", _mailbox.Root, "What Google says this account holds, and how much of it is on this PC."));
        StartMailbox();
        _colour = Region(ColourCard);
        parts.Add(Group("Thread colour", _colour.Root, "The colour marks this account's conversations in the list, the rail and the composer."));
        parts.Add(Group("Where it shows", WhereItShows()));
        var current = _page.Preferences;
        var notify = Card(
            Row("Notify for", Popup([.. Enum.GetValues<NotifyScope>().Select(scope => (scope.Title(), scope))], current.Notify, _page.SetNotify, "Notify for")),
            Row("Sound", Popup([.. Enum.GetValues<NotificationSound>().Select(sound => (sound.Title(), sound))], current.Sound, _page.SetSound, "Sound")));
        parts.Add(Group("Notifications", notify));
        if (_services is not null)
        {
            _aliases = Region(AliasesCard);
            parts.Add(Group("Aliases", _aliases.Root));
            _ = LoadAliasesAsync();
        }

        _signatures = Region(SignatureCard);
        parts.Add(Group("Signature", _signatures.Root));
        _ = LoadAsync();
        return Stack([.. parts]);
    }

    /// <summary>Follows the account's counts and download. Updates arrive off the UI thread; the card is rebuilt on it.</summary>
    private void StartMailbox()
    {
        var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        var model = new AccountMailboxModel(Model.Services.Accounts, Account.Id);
        model.PropertyChanged += (_, _) => queue.TryEnqueue(() => _mailbox?.Rebuild());
        _mailboxModel = model;
        // The relative time moves on its own; the numbers move with the updates.
        _clock = queue.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(30);
        _clock.Tick += (_, _) => _mailbox?.Rebuild();
        _clock.Start();
        _ = UiTasks.RunAsync(model.FollowAsync);
    }

    public override void Close()
    {
        _clock?.Stop();
        _mailboxModel?.Dispose();
        base.Close();
    }

    private UIElement MailboxCard()
    {
        var text = _mailboxModel?.Text ?? new AccountMailboxText(new AccountMailboxSummary(), DateTimeOffset.UtcNow);
        UIElement Value(string title, string value)
        {
            var block = Text(value, GnToken.Text2);
            block.IsTextSelectionEnabled = true;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(block, title + ", " + value);
            return block;
        }

        var rows = new List<UIElement>
        {
            Row("Messages", Value("Messages", text.Messages)),
            Row("Inbox", Value("Inbox", text.Inbox)),
            Row("Downloaded", Value("Downloaded", text.Downloaded)),
        };
        if (text.Storage is { } storage)
        {
            rows.Add(Row("Stored on this PC", Value("Stored on this PC", storage)));
        }

        rows.Add(Row("Last synced", Value("Last synced", text.LastSynced)));
        return Card([.. rows]);
    }

    private async Task LoadAsync()
    {
        await _page.LoadAsync();
        _signatures?.Rebuild();
    }

    /// <summary>The app password of the account: a banner when Google stopped accepting it, the row to replace it, and the form.</summary>
    private UIElement SignInSection()
    {
        var parts = new List<UIElement>();
        if (_page.NeedsSignIn)
        {
            var texts = Column(2, Text("Google needs a new app password.", GnToken.Text, GnFont.Control, FontWeights.Bold), Text($"The old one was revoked or changed. Add a new one to keep syncing {Account.Email}.", GnToken.Text2, GnFont.Hint, wrap: true));
            var banner = new Grid { ColumnSpacing = GnSpacing.M };
            banner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            banner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            banner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = Icon("\uE783", 18, GnToken.Danger);
            Grid.SetColumn(texts, 1);
            var update = PrimaryButton("Update app password", ShowForm);
            Grid.SetColumn(update, 2);
            banner.Children.Add(icon);
            banner.Children.Add(texts);
            banner.Children.Add(update);
            banner.Margin = new Thickness(GnSpacing.M);
            parts.Add(Card(banner));
        }

        if (_showsPasswordForm)
        {
            parts.Add(PasswordForm());
        }

        var status = Text(_page.NeedsSignIn ? "Needs a new app password" : "Connected with an app password", _page.NeedsSignIn ? GnToken.Danger : GnToken.Text2);
        var row = Row("App password", RowOf(GnSpacing.M, status, SecondaryButton(_showsPasswordForm ? "Hide" : "Update app password", () =>
        {
            _showsPasswordForm = !_showsPasswordForm;
            _signIn?.Rebuild();
        })));
        parts.Add(Group("Sign-in", Card(row), "The app password stays on this PC, protected for your Windows user. Changing your Google password revokes it."));
        return Column(GnSpacing.L, [.. parts]);
    }

    private void ShowForm()
    {
        _showsPasswordForm = true;
        _signIn?.Rebuild();
    }

    private Border PasswordForm()
    {
        var box = AppPasswordViews.CreatePasswordBox(T.Brush, _newPassword);
        box.MaxWidth = 380;
        box.HorizontalAlignment = HorizontalAlignment.Left;
        var save = PrimaryButton(_page.Updating ? "Checking…" : "Verify and Save", () => _ = UiTasks.RunAsync(SaveAsync));
        save.IsEnabled = AppPasswordInput.IsComplete(_newPassword) && !_page.Updating;
        box.PasswordChanged += (_, _) =>
        {
            _newPassword = box.Password;
            save.IsEnabled = AppPasswordInput.IsComplete(_newPassword) && !_page.Updating;
        };
        box.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Enter && save.IsEnabled)
            {
                args.Handled = true;
                _ = UiTasks.RunAsync(SaveAsync);
            }
        };
        var parts = new List<UIElement> { Text($"New app password for {Account.Email}", GnToken.Text, GnFont.Control, FontWeights.Bold), box };
        if (_page.Problem is { } problem)
        {
            parts.Add(Text(problem, GnToken.Danger, GnFont.Hint, wrap: true));
        }

        parts.Add(AppPasswordViews.Help(T.Brush, () => _ = AppPasswordViews.ShowStepsAsync(Host.XamlRoot, Host.Theme, T.Brush)));
        var buttons = RowOf(GnSpacing.S, save);
        if (_page.Updating)
        {
            buttons.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16 });
        }

        parts.Add(buttons);
        var form = Column(GnSpacing.M, [.. parts]);
        form.Margin = new Thickness(GnSpacing.M);
        return Card(form);
    }

    private async Task SaveAsync()
    {
        if (await _page.UpdateAppPasswordAsync(AppPasswordInput.Normalized(_newPassword)))
        {
            _newPassword = string.Empty;
            _showsPasswordForm = false;
            _signIn?.Rebuild();
        }
    }

    private StackPanel Header()
    {
        var spool = new Controls.AccountSpoolControl { Kind = Controls.SpoolKind.Account, Initial = Account.Initial, TintKey = GNative.Desktop.ViewModels.TintKeys.For(Model.Tint(Account.Id)), IsActive = false };
        var field = Field("Description", _page.Description, _page.SetDescription, width: 280);
        var texts = Column(6, Text(Account.Email, GnToken.Text2), field);
        return RowOf(GnSpacing.L, spool, texts);
    }

    private UIElement ColourCard()
    {
        var colour = _page.Colour;
        var wrap = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, MaximumRowsOrColumns = 8, ItemWidth = 40, ItemHeight = 40 };
        foreach (var entry in ThreadColourModel.Palette)
        {
            var captured = entry;
            var selected = colour.Tint == entry.Tint;
            var swatch = new Grid { Width = 28, Height = 28 };
            swatch.Children.Add(new Ellipse { Width = 28, Height = 28, Fill = T.Tint(entry.Tint) });
            if (selected)
            {
                swatch.Children.Add(new Ellipse { Width = 34, Height = 34, StrokeThickness = 2, Stroke = T.Brush(GnToken.Text) });
            }

            var button = new Button { Content = swatch, Style = (Style)Application.Current.Resources["GnPlainButtonStyle"], Width = 40, Height = 40, Padding = new Thickness(0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, entry.Name + (selected ? ", selected" : string.Empty));
            ToolTipService.SetToolTip(button, entry.Name);
            button.Click += (_, _) =>
            {
                colour.Select(captured);
                _colour?.Rebuild();
            };
            wrap.Children.Add(button);
        }

        var summary = RowOf(GnSpacing.S, Dot(() => colour.Tint, 14), Text(colour.Title, GnToken.Text, GnFont.Control, FontWeights.Medium), Text(colour.DarkLine + ", " + colour.LightLine, GnToken.Text3, GnFont.Hint, mono: true));
        var parts = new List<UIElement> { new Grid { Padding = new Thickness(GnSpacing.M), Children = { wrap } }, Row("Selected", summary), Row("Custom colour", SecondaryButton(colour.CustomOpen ? "Hide" : "Choose…", () =>
        {
            colour.CustomOpen = !colour.CustomOpen;
            _colour?.Rebuild();
        })) };
        if (colour.CustomOpen)
        {
            parts.Add(CustomEditor(colour));
        }

        return Card([.. parts]);
    }

    private StackPanel CustomEditor(ThreadColourModel colour)
    {
        var strip = new Rectangle { Height = 14, RadiusX = 7, RadiusY = 7, MinWidth = 240 };
        var stops = new GradientStopCollection();
        for (var hue = 0; hue <= 360; hue += 60)
        {
            stops.Add(new GradientStop { Offset = hue / 360.0, Color = GNative.App.Theming.ThemeResources.ToColor(GnRgb.Parse(HexColor.FromHue(hue))) });
        }

        strip.Fill = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 0), GradientStops = stops };
        var hex = Field("#RRGGBB", colour.Hex, colour.SetHex, mono: true, width: 110);
        var slider = StyledSlider(0, 360, 1, colour.Hue, colour.SetHue, "Hue");
        colour.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ThreadColourModel.Hex) && hex.Text != colour.Hex)
            {
                hex.Text = colour.Hex;
            }
        };
        var use = PrimaryButton("Use This Colour", () =>
        {
            if (colour.UseColour())
            {
                _colour?.Rebuild();
            }
        });
        var content = Column(GnSpacing.S, strip, slider, RowOf(GnSpacing.S, hex, use));
        content.Margin = new Thickness(GnSpacing.L);
        return content;
    }

    /// <summary>The account colour on a list row, in the rail and on the composer, in both themes.</summary>
    private Grid WhereItShows()
    {
        UIElement Sample(GnTheme theme)
        {
            var tint = _page.Colour.Tint;
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var bar = new Rectangle { Width = 3, Height = 34, RadiusX = 1.5, RadiusY = 1.5, Fill = ThemeBinder.Fixed(tint, theme) };
            var texts = Column(2, Text("Lia Moreno", GnToken.Text, GnFont.Sender, FontWeights.SemiBold), Text("Weekend plans", GnToken.Text2, GnFont.Hint));
            ((TextBlock)((StackPanel)texts).Children[0]).Foreground = ThemeBinder.Fixed(GnToken.Text, theme);
            ((TextBlock)((StackPanel)texts).Children[1]).Foreground = ThemeBinder.Fixed(GnToken.Text2, theme);
            Grid.SetColumn(texts, 1);
            row.Children.Add(bar);
            row.Children.Add(texts);
            var send = new Border { Background = ThemeBinder.Fixed(tint, theme), CornerRadius = new CornerRadius(GnRadius.Control), Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Left, Child = new TextBlock { Text = "Send", FontSize = GnFont.Control, Foreground = ThemeBinder.Fixed(GnToken.OnAcc, theme), FontWeight = FontWeights.SemiBold } };
            var panel = new Border { Background = ThemeBinder.Fixed(GnToken.BgSurface, theme), CornerRadius = new CornerRadius(GnRadius.Row), Padding = new Thickness(GnSpacing.M), Child = Column(GnSpacing.S, row, send), BorderBrush = ThemeBinder.Fixed(GnToken.Border, theme), BorderThickness = new Thickness(1) };
            return panel;
        }

        var columns = Columns(Sample(GnTheme.Dark), Sample(GnTheme.Light));
        return columns;
    }

    private async Task LoadAliasesAsync()
    {
        if (_services is null)
        {
            return;
        }

        _aliasList = await _services.AliasesAsync(Account.Id);
        _aliases?.Rebuild();
    }

    private UIElement AliasesCard()
    {
        var rows = new List<UIElement>();
        foreach (var alias in _aliasList)
        {
            var chosen = alias;
            var remove = SecondaryButton("Remove", () => _ = UiTasks.RunAsync(() => SaveAliasesAsync([.. _aliasList.Where(item => item != chosen)], clearsFields: false)), "Remove " + alias.Email);
            remove.IsEnabled = !_aliasSaving;
            rows.Add(Row(alias.Name ?? "No name", RowOf(GnSpacing.M, Text(alias.Email, GnToken.Text2), remove)));
        }

        var address = Field("name@example.com", _aliasAddress, value => _aliasAddress = value, width: 200);
        var name = Field("Name (optional)", _aliasName, value => _aliasName = value, width: 140);
        foreach (var box in new[] { address, name })
        {
            box.KeyDown += (_, args) =>
            {
                if (args.Key == Windows.System.VirtualKey.Enter)
                {
                    args.Handled = true;
                    _ = UiTasks.RunAsync(AddAliasAsync);
                }
            };
        }

        var add = PrimaryButton("Add", () => _ = UiTasks.RunAsync(AddAliasAsync), "Add alias");
        add.IsEnabled = !_aliasSaving;
        rows.Add(Row("Add an alias", RowOf(GnSpacing.S, address, name, add)));
        var notes = new StackPanel { Spacing = 4, Margin = new Thickness(GnSpacing.M, 10, GnSpacing.M, 0) };
        if (_aliasProblem is not null)
        {
            notes.Children.Add(Text(_aliasProblem, GnToken.Danger, GnFont.Hint, wrap: true));
        }

        notes.Children.Add(Hint("Add addresses you verified in Gmail under Settings → Accounts → Send mail as."));
        return Column(GnSpacing.S, Card([.. rows]), notes);
    }

    private async Task AddAliasAsync()
    {
        var email = _aliasAddress.Trim();
        if (email.Length == 0 || _aliasSaving)
        {
            return;
        }

        if (_aliasList.Any(item => string.Equals(item.Email, email, StringComparison.OrdinalIgnoreCase)))
        {
            _aliasProblem = "This address is already in the list.";
            _aliases?.Rebuild();
            return;
        }

        var name = _aliasName.Trim();
        await SaveAliasesAsync([.. _aliasList, new EmailAddress(email, name.Length == 0 ? null : name)], clearsFields: true);
    }

    private async Task SaveAliasesAsync(IReadOnlyList<EmailAddress> next, bool clearsFields)
    {
        if (_services is null || _aliasSaving)
        {
            return;
        }

        _aliasSaving = true;
        _aliasProblem = null;
        try
        {
            await _services.SetAliasesAsync(next, Account.Id);
            _aliasList = await _services.AliasesAsync(Account.Id);
            if (clearsFields)
            {
                _aliasAddress = string.Empty;
                _aliasName = string.Empty;
            }
        }
        catch (AppServicesException error) when (error.Kind == AppServicesErrorKind.InvalidAlias)
        {
            _aliasProblem = "Enter a valid email address, like name@example.com.";
        }
        catch (AppServicesException)
        {
            _aliasProblem = "Couldn't save the aliases. Try again.";
        }
        finally
        {
            _aliasSaving = false;
            _aliases?.Rebuild();
        }
    }

    private UIElement SignatureCard()
    {
        // An empty id stands for "none": a popup value cannot be null.
        var options = new List<(string, string)> { ("None", string.Empty) };
        options.AddRange(_page.Signatures.Select(signature => (signature.Name, signature.Id)));
        static string? Id(string value) => value.Length == 0 ? null : value;
        var current = _page.Preferences;
        return Card(
            Row("New messages", Popup(options, current.NewMessageSignatureId ?? string.Empty, value => _page.SetNewMessageSignature(Id(value)), "New message signature", 160)),
            Row("Replies and forwards", Popup(options, current.ReplySignatureId ?? string.Empty, value => _page.SetReplySignature(Id(value)), "Reply signature", 160)),
            Row("Edit signatures", SecondaryButton("Edit Signatures…", () =>
                _page.EditSignatures()), "Signatures are written once, in Writing, and shared by every account."));
    }
}
