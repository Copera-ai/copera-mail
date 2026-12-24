using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Design;

namespace GNative.Desktop.Settings;

/// <summary>The Text Size card: the scale of the preview row and the sentence under it.</summary>
public static class TextSizeModel
{
    /// <summary>Scale of the preview row: step 1 is the standard 1.0.</summary>
    public static double Scale(TextSize size) => 0.92 + (0.08 * size.Step);

    public static string Caption(TextSize size) =>
        $"Size {size.Step + 1} of {TextSize.Steps}. The list, the conversation and the composer all follow it.";
}

/// <summary>The "Thread colour" card of an account's page: the 16 colours, the custom colour and its hue strip.</summary>
public sealed class ThreadColourModel : ViewModels.ObservableObject
{
    private readonly SettingsModel _settings;
    private readonly AccountId _account;
    private bool _customOpen;
    private double _hue = 190;
    private string _hex = "#3FA7D6";

    public ThreadColourModel(SettingsModel settings, AccountId account)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _account = account;
    }

    public static IReadOnlyList<AccountPalette.Entry> Palette => AccountPalette.Entries;

    public AccountTint Tint => _settings.Tint(_account);

    /// <summary>The palette name of the colour, or null for a custom one.</summary>
    public string? PaletteName => AccountPalette.NameOf(Tint);

    public string Title => PaletteName ?? "Custom";

    public string DarkLine => $"{Tint.DarkHex} dark";

    public string LightLine => $"{Tint.LightHex} light";

    public bool CustomOpen
    {
        get => _customOpen;
        set => Set(ref _customOpen, value);
    }

    public double Hue => _hue;

    public string Hex => _hex;

    public bool HexIsValid => HexColor.IsValid(_hex);

    public void Select(AccountPalette.Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _settings.Colors.SetTint(entry.Tint, _account);
        RaiseTint();
    }

    /// <summary>The strip moved: the hex follows.</summary>
    public void SetHue(double degrees)
    {
        _hue = Math.Min(Math.Max(degrees, 0), 360);
        _hex = HexColor.FromHue(_hue);
        Raise(nameof(Hue));
        Raise(nameof(Hex));
        Raise(nameof(HexIsValid));
    }

    /// <summary>The hex was typed: the handle follows when it is a colour.</summary>
    public void SetHex(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _hex = text;
        if (HexColor.IsValid(text) && HexColor.Hue(text) is { } degrees && Math.Abs(degrees - _hue) > 1)
        {
            _hue = degrees;
            Raise(nameof(Hue));
        }

        Raise(nameof(Hex));
        Raise(nameof(HexIsValid));
    }

    /// <summary>"Use Colour": stores the pair derived from the hex. False when the hex is not a colour.</summary>
    public bool UseColour()
    {
        if (HexColor.Normalize(_hex) is not { } normal || _settings.Colors.SetCustomColor(normal, _account) is null)
        {
            return false;
        }

        RaiseTint();
        return true;
    }

    private void RaiseTint()
    {
        Raise(nameof(Tint));
        Raise(nameof(PaletteName));
        Raise(nameof(Title));
        Raise(nameof(DarkLine));
        Raise(nameof(LightLine));
    }
}
