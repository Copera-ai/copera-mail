namespace GNative.Core.Preferences;

/// <summary>A rectangle in screen coordinates: the origin is the top left corner and y grows downwards (Windows).</summary>
public readonly record struct ScreenRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;

    public double Bottom => Top + Height;

    public double MidX => Left + (Width / 2);
}

public readonly record struct ScreenSize(double Width, double Height);

public readonly record struct ScreenPoint(double X, double Y);

/// <summary>The frame arithmetic of the sign-in code pop-up. Pure, in Windows coordinates (origin at the top left, y down).</summary>
public static class CodeHUDPlacement
{
    /// <summary>Gap to the side edge for the right-hand positions.</summary>
    public const double SideMargin = 16;

    public const double DefaultOffset = 120;

    /// <summary>Allowed range of the distance from the edge, in device-independent pixels.</summary>
    public const double MinimumOffset = 40;

    public const double MaximumOffset = 300;

    public static string Title(this CodeHUDPosition position) => position switch
    {
        CodeHUDPosition.BottomCenter => "Bottom center",
        CodeHUDPosition.TopCenter => "Top center",
        CodeHUDPosition.TopRight => "Top right",
        _ => "Bottom right",
    };

    /// <summary>
    /// The top left corner of a pop-up of <paramref name="size"/> inside <paramref name="workArea"/> (the screen without the taskbar).
    /// <paramref name="offset"/> is the distance from the top or bottom edge, whichever the position is on.
    /// </summary>
    public static ScreenPoint Origin(ScreenRect workArea, ScreenSize size, CodeHUDPosition position, double offset)
    {
        var distance = Math.Min(Math.Max(offset, MinimumOffset), MaximumOffset);
        var x = position is CodeHUDPosition.BottomCenter or CodeHUDPosition.TopCenter
            ? workArea.MidX - (size.Width / 2)
            : workArea.Right - size.Width - SideMargin;
        var y = position is CodeHUDPosition.BottomCenter or CodeHUDPosition.BottomRight
            ? workArea.Bottom - size.Height - distance
            : workArea.Top + distance;
        return new ScreenPoint(x, y);
    }
}
