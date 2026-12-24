using GNative.App.Settings;
using GNative.Core.Model;
using GNative.Desktop.Composer;
using GNative.Desktop.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace GNative.App.Composer;

/// <summary>
/// One recipient line (To, Cc or Bcc): chips for the people already added and a text box for the next. A comma, semicolon, Enter,
/// Tab or leaving the box turns the typed text into addresses; a pasted list is split. Contacts are suggested while typing.
/// </summary>
internal sealed class RecipientLine : Grid, IDisposable
{
    private readonly ComposerModel _model;
    private readonly RecipientField _kind;
    private readonly IContactSuggesting? _contacts;
    private readonly ThemeBinder _theme;
    private readonly WrapPanel _chips = new();
    private readonly TextBox _input = new();
    private readonly Popup _popup = new() { IsLightDismissEnabled = false };
    private readonly ListView _list = new();
    private CancellationTokenSource? _query;

    public RecipientLine(ComposerModel model, RecipientField kind, string label, IContactSuggesting? contacts, ThemeBinder theme)
    {
        _model = model;
        _kind = kind;
        _contacts = contacts;
        _theme = theme;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Padding = new Thickness(0, 4, 0, 4);
        var caption = new TextBlock { Text = label, FontSize = GnFont.Hint, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0) };
        caption.Foreground = theme.Brush(GnToken.Text3);
        SetColumn(caption, 0);
        Children.Add(caption);

        _input.BorderThickness = new Thickness(0);
        _input.Background = null;
        _input.MinWidth = 160;
        _input.FontSize = GnFont.Control;
        _input.Foreground = theme.Brush(GnToken.Text);
        _input.Resources["TextControlBackgroundFocused"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _input.Resources["TextControlBackgroundPointerOver"] = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        AutomationProperties.SetName(_input, label + " recipients");
        _input.KeyDown += OnKeyDown;
        _input.LostFocus += async (_, _) =>
        {
            await Task.Delay(120);
            Commit();
            _popup.IsOpen = false;
        };
        _input.TextChanged += async (_, _) =>
        {
            if (_input.Text.EndsWith(',') || _input.Text.EndsWith(';'))
            {
                Commit();
                return;
            }

            await SuggestAsync();
        };
        _input.Paste += (_, _) => _ = DispatcherQueue.TryEnqueue(Commit);
        _chips.Children.Add(_input);
        SetColumn(_chips, 1);
        Children.Add(_chips);

        _list.SelectionMode = ListViewSelectionMode.Single;
        _list.MaxHeight = 240;
        _list.Width = 320;
        _list.ItemClick += (_, args) => Choose((ContactSuggestion)args.ClickedItem);
        _list.IsItemClickEnabled = true;
        var host = new Border { Child = _list, CornerRadius = new CornerRadius(GnRadius.Control), BorderThickness = new Thickness(1) };
        host.Background = theme.Brush(GnToken.BgRaised);
        host.BorderBrush = theme.Brush(GnToken.Border);
        _popup.Child = host;
        Children.Add(_popup);
        Unloaded += (_, _) => Dispose();
        Render();
    }

    public void Dispose()
    {
        _query?.Cancel();
        _query?.Dispose();
        _query = null;
    }

    /// <summary>Redraws the chips from the model (after an add, a remove or a reply restoring the message).</summary>
    public void Render()
    {
        _chips.Children.Clear();
        foreach (var address in Current())
        {
            _chips.Children.Add(Chip(address));
        }

        _chips.Children.Add(_input);
    }

    private IReadOnlyList<EmailAddress> Current() => _kind switch
    {
        RecipientField.To => _model.To,
        RecipientField.Cc => _model.Cc,
        _ => _model.Bcc,
    };

    private Border Chip(EmailAddress address)
    {
        var valid = address.IsValid();
        var text = new TextBlock { Text = address.DisplayName(), FontSize = GnFont.Hint, VerticalAlignment = VerticalAlignment.Center };
        text.Foreground = _theme.Brush(valid ? GnToken.Text : GnToken.Danger);
        var remove = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 9, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") },
            Padding = new Thickness(4),
            Background = null,
            BorderThickness = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
        };
        AutomationProperties.SetName(remove, "Remove " + address.Email);
        remove.Click += (_, _) =>
        {
            _model.RemoveRecipient(address, _kind);
            Render();
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        row.Children.Add(text);
        row.Children.Add(remove);
        var chip = new Border { Child = row, Padding = new Thickness(8, 2, 2, 2), CornerRadius = new CornerRadius(GnRadius.Chip + 8), BorderThickness = new Thickness(1) };
        chip.Background = _theme.Brush(GnToken.BgInset);
        chip.BorderBrush = _theme.Brush(valid ? GnToken.Border : GnToken.Danger);
        ToolTipService.SetToolTip(chip, address.Formatted());
        return chip;
    }

    public void FocusInput() => _input.Focus(FocusState.Programmatic);

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        switch (args.Key)
        {
            case VirtualKey.Enter or VirtualKey.Tab when _popup.IsOpen && _list.SelectedItem is ContactSuggestion picked:
                args.Handled = true;
                Choose(picked);
                break;
            case VirtualKey.Enter when _input.Text.Trim().Length > 0:
            case VirtualKey.Tab when _input.Text.Trim().Length > 0:
                args.Handled = true;
                Commit();
                break;
            case VirtualKey.Back when _input.Text.Length == 0 && Current().Count > 0:
                args.Handled = true;
                _model.RemoveRecipient(Current()[^1], _kind);
                Render();
                break;
            case VirtualKey.Down when _popup.IsOpen:
                args.Handled = true;
                _list.SelectedIndex = Math.Min(_list.SelectedIndex + 1, _list.Items.Count - 1);
                break;
            case VirtualKey.Up when _popup.IsOpen:
                args.Handled = true;
                _list.SelectedIndex = Math.Max(_list.SelectedIndex - 1, 0);
                break;
            case VirtualKey.Escape when _popup.IsOpen:
                args.Handled = true;
                _popup.IsOpen = false;
                break;
            default:
                break;
        }
    }

    private void Commit()
    {
        var text = _input.Text.Trim().TrimEnd(',', ';');
        if (text.Length == 0)
        {
            return;
        }

        var parsed = ComposerAddresses.ParseList(text);
        if (parsed.Count == 0)
        {
            // Not an address yet: keep it so the user can fix it.
            return;
        }

        _input.Text = string.Empty;
        foreach (var address in parsed)
        {
            _model.AddRecipient(address, _kind);
        }

        Render();
        _popup.IsOpen = false;
    }

    private void Choose(ContactSuggestion suggestion)
    {
        _input.Text = string.Empty;
        _model.AddRecipient(new EmailAddress(suggestion.Email, string.IsNullOrEmpty(suggestion.Name) ? null : suggestion.Name), _kind);
        _popup.IsOpen = false;
        Render();
        _input.Focus(FocusState.Programmatic);
    }

    private async Task SuggestAsync()
    {
        _query?.Cancel();
        _query?.Dispose();
        var text = _input.Text.Trim();
        if (_contacts is null || text.Length < 2 || text.Contains(',', StringComparison.Ordinal))
        {
            _popup.IsOpen = false;
            return;
        }

        var source = _query = new CancellationTokenSource();
        try
        {
            await Task.Delay(120, source.Token);
            var found = await _contacts.SuggestionsAsync(text, 6, source.Token);
            if (source.IsCancellationRequested)
            {
                return;
            }

            var taken = Current().Select(address => address.Id()).ToHashSet(StringComparer.Ordinal);
            var items = found.Where(item => !taken.Contains(item.Email.ToLowerInvariant())).ToList();
            _list.ItemsSource = items;
            _list.ItemTemplate = null;
            _list.DisplayMemberPath = nameof(ContactSuggestion.Email);
            _list.SelectedIndex = items.Count > 0 ? 0 : -1;
            var origin = _input.TransformToVisual(this).TransformPoint(new Windows.Foundation.Point(0, _input.ActualHeight + 4));
            _popup.XamlRoot = XamlRoot;
            _popup.HorizontalOffset = origin.X;
            _popup.VerticalOffset = origin.Y;
            _popup.IsOpen = items.Count > 0;
        }
        catch (OperationCanceledException)
        {
            // A newer keystroke replaced this query.
        }
    }
}

