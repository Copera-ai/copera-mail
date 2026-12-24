using GNative.Core.Preferences;

namespace GNative.Desktop.Shell;

/// <summary>A rectangle in physical pixels, origin at the top left, y down (the Windows screen).</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;
}

/// <summary>
/// The frame arithmetic of the pop-up (CodeHUDPlacement.swift). Pure. Windows coordinates have y pointing down, so the Mac's "bottom
/// edge plus offset" is "bottom edge minus offset minus height" here. The offset is the setting in device-independent pixels, scaled
/// by the monitor's DPI.
/// </summary>
public static class HudPlacement
{
    /// <summary>Allowed range of the distance from the edge, in device-independent pixels.</summary>
    public static readonly (double Lower, double Upper) OffsetRange = (CodeHUDPlacement.MinimumOffset, CodeHUDPlacement.MaximumOffset);

    public const double DefaultOffset = CodeHUDPlacement.DefaultOffset;

    /// <summary>Gap to the side edge for the right-hand positions, in device-independent pixels.</summary>
    public const double SideMargin = CodeHUDPlacement.SideMargin;

    /// <summary>
    /// The top left corner of a pop-up of <paramref name="width"/> by <paramref name="height"/> pixels inside <paramref name="workArea"/>
    /// (the monitor without the taskbar). <paramref name="offset"/> is the distance from the top or bottom edge, whichever the
    /// position is on; <paramref name="scale"/> is the monitor scale (1.0 at 96 DPI).
    /// </summary>
    public static (int X, int Y) Origin(PixelRect workArea, int width, int height, CodeHUDPosition position, double offset, double scale = 1.0)
    {
        var distance = (int)Math.Round(Math.Clamp(offset, OffsetRange.Lower, OffsetRange.Upper) * scale);
        var x = position switch
        {
            CodeHUDPosition.BottomCenter or CodeHUDPosition.TopCenter => workArea.X + ((workArea.Width - width) / 2),
            CodeHUDPosition.TopRight or CodeHUDPosition.BottomRight => workArea.Right - width - (int)Math.Round(SideMargin * scale),
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };
        var y = position switch
        {
            CodeHUDPosition.BottomCenter or CodeHUDPosition.BottomRight => workArea.Bottom - distance - height,
            CodeHUDPosition.TopCenter or CodeHUDPosition.TopRight => workArea.Y + distance,
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };
        return (x, y);
    }
}

/// <summary>What the HUD shows: a code, a sign-in link, or a plain notice ("Sent late").</summary>
public sealed record HudContent
{
    public required HudKind Kind { get; init; }

    /// <summary>"GitHub, to Nodo".</summary>
    public string Source { get; init; } = string.Empty;

    /// <summary>The account's tint key (<c>GN.Tint.*</c>): the ring.</summary>
    public string TintKey { get; init; } = string.Empty;

    /// <summary>The code, or the link, or the notice's title.</summary>
    public string Headline { get; init; } = string.Empty;

    /// <summary>The notice's text.</summary>
    public string Detail { get; init; } = string.Empty;

    public Uri? Link { get; init; }

    /// <summary>The sender's logo from the avatar cache; the glyph shows when there is none.</summary>
    public string? LogoPath { get; init; }

    public HudGlyph Glyph { get; init; } = HudGlyph.Number;

    /// <summary>The button's text: "Copy code", "Open link", none for a notice.</summary>
    public string? ButtonText => Kind switch
    {
        HudKind.Code => "Copy Code",
        HudKind.Link => "Open Link",
        _ => null,
    };
}

public enum HudKind
{
    Code,
    Link,
    Notice,
}

public enum HudGlyph
{
    Number,
    Document,
    Paperplane,
}

/// <summary>The window that shows the card: always on top, not taking the focus. The app implements it; tests use a fake.</summary>
public interface IHudPresenter
{
    /// <summary><paramref name="onAction"/> runs when the card's button is clicked (the presenter closes the card after it).</summary>
    void Show(HudContent content, CodeHUDPosition position, double offset, Action? onAction);

    void Move(CodeHUDPosition position, double offset);

    void Hide();
}

/// <summary>
/// The sign-in HUD (CodeHUDController): a card on the screen of the active window, over other apps, without taking the focus. It leaves
/// by itself. A new one replaces the one on screen.
/// </summary>
public sealed class HudController(IHudPresenter presenter, TimeProvider? time = null) : IDisposable
{
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromSeconds(9);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private ITimer? _timer;

    public bool IsShowing { get; private set; }

    public void Show(HudContent content, CodeHUDPosition position, double offset, TimeSpan? duration = null, Action? action = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        Dismiss();
        IsShowing = true;
        presenter.Show(content, position, offset, () =>
        {
            action?.Invoke();
            Dismiss();
        });
        ScheduleDismiss(duration ?? DefaultDuration);
    }

    /// <summary>Moves the card that is on screen (the settings preview follows the controls live) and keeps it there a little longer.</summary>
    public void Reposition(CodeHUDPosition position, double offset, TimeSpan keepFor)
    {
        if (!IsShowing)
        {
            return;
        }

        presenter.Move(position, offset);
        ScheduleDismiss(keepFor);
    }

    public void Dismiss()
    {
        _timer?.Dispose();
        _timer = null;
        if (IsShowing)
        {
            IsShowing = false;
            presenter.Hide();
        }
    }

    public void Dispose() => Dismiss();

    private void ScheduleDismiss(TimeSpan after)
    {
        _timer?.Dispose();
        _timer = _time.CreateTimer(_ => Dismiss(), null, after, Timeout.InfiniteTimeSpan);
    }
}
