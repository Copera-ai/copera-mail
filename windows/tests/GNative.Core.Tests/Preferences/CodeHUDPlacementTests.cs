using GNative.Core.Preferences;

namespace GNative.Core.Tests.Preferences;

// Ported from Tests/GNCoreTests/System/CodeHUDPlacementTests.swift. The Mac works in AppKit coordinates (y up); Windows has the origin
// at the top left, so the same numbers are expressed with y down: a 1440 x 900 screen with a 48 px taskbar at the bottom.
public class CodeHUDPlacementTests
{
    private static readonly ScreenRect WorkArea = new(0, 0, 1440, 852);
    private static readonly ScreenSize Size = new(372, 92);

    private static ScreenPoint Origin(CodeHUDPosition position, double offset = 120) => CodeHUDPlacement.Origin(WorkArea, Size, position, offset);

    [Fact]
    public void BottomCenterIsCenteredAndRaisedAboveTheWorkAreaBottom() =>
        Assert.Equal(new ScreenPoint(534, 640), Origin(CodeHUDPosition.BottomCenter));

    [Fact]
    public void TheOtherPositionsUseTheirEdges()
    {
        Assert.Equal(new ScreenPoint(534, 120), Origin(CodeHUDPosition.TopCenter));
        Assert.Equal(new ScreenPoint(1440 - 372 - 16, 120), Origin(CodeHUDPosition.TopRight));
        Assert.Equal(new ScreenPoint(1440 - 372 - 16, 640), Origin(CodeHUDPosition.BottomRight));
    }

    [Fact]
    public void TheOffsetMovesItAndIsClamped()
    {
        Assert.Equal(460, Origin(CodeHUDPosition.BottomCenter, 300).Y);
        Assert.Equal(720, Origin(CodeHUDPosition.BottomCenter, 0).Y);
        Assert.Equal(460, Origin(CodeHUDPosition.BottomCenter, 9_999).Y);
    }

    [Fact]
    public void AScreenNotAtTheOriginIsRespected()
    {
        var second = new ScreenRect(1440, -200, 1920, 1080);
        var point = CodeHUDPlacement.Origin(second, Size, CodeHUDPosition.BottomCenter, 120);
        Assert.Equal(new ScreenPoint(1440 + 960 - 186, 668), point);
    }

    [Fact]
    public void SavedGeneralSettingsWithoutAPositionDecodeToBottomCenter()
    {
        const string old = """{"loginCodeDisplay":"notification","hideDockIcon":true}""";
        var decoded = TolerantCoding.Decode(new GeneralPreferences(), old);
        Assert.True(decoded.CodeHudPosition == CodeHUDPosition.BottomCenter && decoded.CodeHudOffset == 120);
        Assert.True(!decoded.ShowLoginCodeHud && decoded.HideDockIcon && decoded.ShowDockBadge);
        var changed = decoded with { CodeHudPosition = CodeHUDPosition.TopRight, CodeHudOffset = 60 };
        Assert.Equal(changed, TolerantCoding.Decode(new GeneralPreferences(), TolerantCoding.Encode(changed)));
    }
}
