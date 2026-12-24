using GNative.Core.Preferences;
using GNative.Desktop.Design;
using GNative.Desktop.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace GNative.App.Settings;

/// <summary>An account's page: description, thread colour, where it shows, notifications, signatures, sign-in.</summary>
internal sealed class AccountPane : PaneBase
{
    private readonly AccountPageModel _page;
    private RebuildHost? _colour;
    private RebuildHost? _signatures;

    public AccountPane(PaneContext context, GNative.Desktop.Mail.RailAccount account)
        : base(context)
    {
        _page = new AccountPageModel(context.Model, account);
    }

    private GNative.Desktop.Mail.RailAccount Account => _page.Account;

    public override UIElement Build()
    {
        var parts = new List<UIElement> { Header() };
        if (_page.NeedsSignIn)
        {
            parts.Add(Group(null, Card(Row("Sign in again", PrimaryButton("Sign In…", () => _ = _page.ReauthenticateAsync()), "Google asked for your password again. Mail stays here meanwhile."))));
        }

        _colour = Region(ColourCard);
        parts.Add(Group("Thread colour", _colour.Root, "The colour marks this account's conversations in the list, the rail and the composer."));
        parts.Add(Group("Where it shows", WhereItShows()));
        var current = _page.Preferences;
        var notify = Card(
            Row("Notify for", Popup([.. Enum.GetValues<NotifyScope>().Select(scope => (scope.Title(), scope))], current.Notify, _page.SetNotify, "Notify for")),
            Row("Sound", Popup([.. Enum.GetValues<NotificationSound>().Select(sound => (sound.Title(), sound))], current.Sound, _page.SetSound, "Sound")));
        parts.Add(Group("Notifications", notify));
        _signatures = Region(SignatureCard);
        parts.Add(Group("Signature", _signatures.Root));
        _ = LoadAsync();
        return Stack([.. parts]);
    }

    private async Task LoadAsync()
    {
        await _page.LoadAsync();
        _signatures?.Rebuild();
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

/// <summary>An account's Filters page: its Gmail filters, an editor and a footnote.</summary>
internal sealed class FiltersPane : PaneBase
{
    private readonly FiltersPageModel _filters;
    private RebuildHost? _body;

    public FiltersPane(PaneContext context, GNative.Desktop.Mail.RailAccount account)
        : base(context)
    {
        _filters = new FiltersPageModel(context.Model, account);
    }

    public override UIElement Build()
    {
        _filters.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(FiltersPageModel.Draft))
            {
                _body?.Rebuild();
            }
        };
        _body = Region(BuildBody);
        _ = _filters.LoadAsync();
        return _body.Root;
    }

    private UIElement BuildBody()
    {
        if (!_filters.Loaded)
        {
            return Hint("Loading filters…");
        }

        var list = new StackPanel();
        foreach (var item in _filters.Filters)
        {
            var captured = item;
            var selected = _filters.Selection == item.Id;
            var content = Column(2, Text(item.Draft.Summary, GnToken.Text, GnFont.Control, FontWeights.Medium), Text(item.Draft.ActionsLine, GnToken.Text3, GnFont.Hint));
            content.Margin = new Thickness(GnSpacing.L, 6, GnSpacing.L, 6);
            var button = RowButton(content, selected, () => _filters.Select(captured));
            list.Children.Add(button);
        }

        var listCard = Card(list, ListFooter(_filters.Count, _filters.Selection is not null && !_filters.IsNew, _filters.StartNew, () => _ = _filters.DeleteSelectedAsync()));
        var parts = new List<UIElement> { Group(_filters.ListTitle, listCard, FiltersPageModel.ListFootnote) };
        if (_filters.Draft is not null)
        {
            parts.Add(Group(_filters.EditorTitle, Editor(_filters.Draft)));
        }

        return Column(GnSpacing.Xl, [.. parts]);
    }

    private StackPanel Editor(FilterDraft draft)
    {
        Grid TextRow(string title, string value, Func<FilterDraft, string, FilterDraft> write) =>
            Row(title, Field(title, value, text => _filters.Edit(current => write(current, text)), width: 280));
        Grid Flag(string title, bool value, Func<FilterDraft, bool, FilterDraft> write) =>
            SwitchRow(title, value, on => _filters.Edit(current => write(current, on)));

        var match = Card(
            TextRow("From", draft.From, (current, text) => current with { From = text }),
            TextRow("To", draft.To, (current, text) => current with { To = text }),
            TextRow("Subject", draft.Subject, (current, text) => current with { Subject = text }),
            TextRow("Has the words", draft.HasWords, (current, text) => current with { HasWords = text }),
            TextRow("Doesn't have", draft.DoesntHave, (current, text) => current with { DoesntHave = text }),
            Flag("Has an attachment", draft.HasAttachment, (current, on) => current with { HasAttachment = on }));
        var labels = new List<(string, string)> { ("Choose a label", string.Empty) };
        labels.AddRange(_filters.Labels.Select(label => (label.Name, label.Id)));
        var actions = Card(
            Flag("Skip the Inbox", draft.SkipInbox, (current, on) => current with { SkipInbox = on }),
            Flag("Mark as read", draft.MarkRead, (current, on) => current with { MarkRead = on }),
            Flag("Star it", draft.Star, (current, on) => current with { Star = on }),
            Flag("Delete it", draft.MoveToTrash, (current, on) => current with { MoveToTrash = on }),
            Flag("Forward it", draft.ForwardEnabled, (current, on) => current with { ForwardEnabled = on }),
            Row("Apply the label", Popup(labels, draft.LabelId ?? string.Empty, id => _filters.SetLabel(id.Length == 0 ? null : id), "Label", 180)));
        if (draft.ForwardEnabled)
        {
            actions = Card(actions, TextRow("Forward to", draft.ForwardTo, (current, text) => current with { ForwardTo = text }));
        }

        UIElement message = _filters.Message is { } text ? Text(text, _filters.Error is null ? GnToken.Text3 : GnToken.Danger, GnFont.Hint, wrap: true) : new Border();
        var buttons = RowOf(GnSpacing.S, SecondaryButton("Cancel", _filters.Cancel), PrimaryButton(_filters.Saving ? "Saving…" : "Save Filter", () => _ = _filters.SaveAsync()));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        ((Button)buttons.Children[1]).IsEnabled = _filters.CanSave;
        return Column(GnSpacing.M, match, actions, message, buttons);
    }
}
