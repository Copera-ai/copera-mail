using GNative.App.Theming;
using GNative.Core.Mime;
using GNative.Desktop.Design;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using WinRT.Interop;

namespace GNative.App.Reader;

/// <summary>
/// "Show Original" (like Gmail): a summary of the message (ids, dates, SPF, DKIM, DMARC) over the source exactly as Gmail holds it,
/// read-only and selectable, with Download Original (the exact bytes, <c>.eml</c>) and Copy to clipboard. The type keeps its old name.
/// </summary>
internal sealed class RawSourceWindow : Window
{
    private const int MaxCharacters = 2_000_000;
    private const double LabelWidth = 92;

    private readonly byte[] _raw;
    private readonly string _text;
    private readonly OriginalSummary _summary;
    private readonly ElementTheme _theme;
    private readonly Action<string> _toast;

    public RawSourceWindow(byte[] raw, ElementTheme theme, Action<string>? toast = null)
    {
        ArgumentNullException.ThrowIfNull(raw);
        _raw = raw;
        _theme = theme;
        _toast = toast ?? (_ => { });
        _text = Decode(raw);
        _summary = OriginalSummary.Parse(raw);
        Title = "Show Original";

        var root = new Grid { RequestedTheme = theme, Background = ThemeResources.Brush(GnToken.BgSurface, theme) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = Toolbar();
        Grid.SetRow(bar, 0);
        var summary = new ScrollViewer
        {
            Content = SummaryTable(),
            MaxHeight = 300,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = ThemeResources.Brush(GnToken.BgSide, theme),
            BorderBrush = ThemeResources.Brush(GnToken.Border, theme),
            BorderThickness = new Thickness(0, 1, 0, 1),
        };
        Grid.SetRow(summary, 1);
        var box = SourceBox();
        Grid.SetRow(box, 2);
        root.Children.Add(bar);
        root.Children.Add(summary);
        root.Children.Add(box);
        Content = root;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(bar);
        root.Loaded += (_, _) => ApplyCaptionColors();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(900, 640));
    }

    /// <summary>Strict UTF-8, else Latin-1, so a legacy message still shows.</summary>
    private static string Decode(byte[] raw)
    {
        try
        {
            return new System.Text.UTF8Encoding(false, true).GetString(raw);
        }
        catch (System.Text.DecoderFallbackException)
        {
            return System.Text.Encoding.Latin1.GetString(raw);
        }
    }

    /// <summary>The title row: it is the caption (drag area) and holds the buttons, left of the caption buttons.</summary>
    private Grid Toolbar()
    {
        var bar = new Grid { Height = 52, Padding = new Thickness(16, 0, 150, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(new TextBlock
        {
            Text = "Show Original",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeResources.Brush(GnToken.Text, _theme),
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var download = new Button { Content = "Download Original" };
        download.Click += async (_, _) => await DownloadAsync();
        var copy = new Button { Content = "Copy to clipboard" };
        copy.Click += (_, _) =>
        {
            MainWindow.CopyToClipboard(_text);
            _toast("Original copied.");
        };
        buttons.Children.Add(download);
        buttons.Children.Add(copy);
        Grid.SetColumn(buttons, 1);
        bar.Children.Add(buttons);
        return bar;
    }

    private void ApplyCaptionColors()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = ThemeResources.Color(GnToken.Text, _theme);
        bar.ButtonInactiveForegroundColor = ThemeResources.Color(GnToken.Text3, _theme);
        bar.ButtonHoverBackgroundColor = ThemeResources.Color(GnToken.BgHover, _theme);
        bar.ButtonHoverForegroundColor = ThemeResources.Color(GnToken.Text, _theme);
        bar.ButtonPressedBackgroundColor = ThemeResources.Color(GnToken.Border, _theme);
        bar.ButtonPressedForegroundColor = ThemeResources.Color(GnToken.Text, _theme);
    }

    private async Task DownloadAsync()
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(OriginalSummary.DownloadFileName(_summary.Subject ?? string.Empty)) };
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            picker.FileTypeChoices.Add("Email message", [".eml"]);
            if (await picker.PickSaveFileAsync() is { } target)
            {
                await File.WriteAllBytesAsync(target.Path, _raw);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _toast("Couldn’t save the original.");
        }
    }

    private Grid SummaryTable()
    {
        var grid = new Grid { Padding = new Thickness(16, 12, 16, 12), RowSpacing = 7 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Row(string label, TextBlock value)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = label, FontSize = 12, Foreground = ThemeResources.Brush(GnToken.Text3, _theme) };
            Grid.SetRow(name, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            grid.Children.Add(name);
            grid.Children.Add(value);
        }

        void Plain(string label, string? text)
        {
            if (text is not null)
            {
                Row(label, Value(text));
            }
        }

        Plain("Message ID", _summary.MessageId);
        Plain("Created at", _summary.CreatedAt(TimeZoneInfo.Local));
        Plain("From", _summary.From);
        Plain("To", _summary.To);
        Plain("Subject", _summary.Subject);
        if (_summary.Spf is { } spf)
        {
            Row("SPF", Verdict(spf, spf.Ip is { } ip ? "with IP " + ip : spf.Domain is { } d ? "with domain " + d : null, quoted: false));
        }

        if (_summary.Dkim is { } dkim)
        {
            Row("DKIM", Verdict(dkim, dkim.Domain is { } d ? "with domain " + d : null, quoted: true));
        }

        if (_summary.Dmarc is { } dmarc)
        {
            Row("DMARC", Verdict(dmarc, null, quoted: true));
        }

        return grid;
    }

    private TextBlock Value(string text) => new()
    {
        Text = text,
        FontSize = 12,
        IsTextSelectionEnabled = true,
        TextWrapping = TextWrapping.Wrap,
        Foreground = ThemeResources.Brush(GnToken.Text, _theme),
    };

    /// <summary>The verdict word in colour (green pass, red failure, grey otherwise), then the detail.</summary>
    private TextBlock Verdict(AuthVerdict verdict, string? detail, bool quoted)
    {
        var token = verdict.IsPass ? GnToken.Ok : verdict.IsFailure ? GnToken.Danger : GnToken.Text2;
        var block = Value(string.Empty);
        block.Text = string.Empty;
        block.Inlines.Add(new Run
        {
            Text = quoted ? "'" + verdict.Verdict + "'" : verdict.Verdict,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeResources.Brush(token, _theme),
        });
        if (detail is not null)
        {
            block.Inlines.Add(new Run { Text = " " + detail });
        }

        return block;
    }

    private TextBox SourceBox()
    {
        var box = new TextBox
        {
            // AcceptsReturn first: a TextBox that doesn't accept returns keeps only the first line of the text it is given.
            AcceptsReturn = true,
            IsReadOnly = true,
            Text = _text.Length > MaxCharacters ? _text[..MaxCharacters] + "\r\n[Cut: the message is longer than this view shows. Download Original has all of it.]" : _text,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            BorderThickness = new Thickness(0),
            Background = ThemeResources.Brush(GnToken.BgSurface, _theme),
            Foreground = ThemeResources.Brush(GnToken.Text, _theme),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        return box;
    }
}
