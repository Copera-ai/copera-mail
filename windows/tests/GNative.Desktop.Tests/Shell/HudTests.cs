using GNative.Core.Preferences;
using GNative.Desktop.Shell;

namespace GNative.Desktop.Tests.Shell;

/// <summary>Ported from CodeHUDPlacementTests.swift, in Windows coordinates (y down, physical pixels).</summary>
public class HudPlacementTests
{
    // A 1920 x 1080 monitor with a 48 px taskbar at the bottom.
    private static readonly PixelRect WorkArea = new(0, 0, 1920, 1032);
    private const int Width = 372;
    private const int Height = 92;

    private static (int X, int Y) Origin(CodeHUDPosition position, double offset = 120, double scale = 1.0) =>
        HudPlacement.Origin(WorkArea, Width, Height, position, offset, scale);

    [Fact]
    public void BottomCenterIsCenteredAndRaisedAboveTheWorkAreaBottom()
    {
        Assert.Equal((774, 1032 - 120 - 92), Origin(CodeHUDPosition.BottomCenter));
    }

    [Fact]
    public void TheOtherPositionsUseTheirEdges()
    {
        Assert.Equal((774, 120), Origin(CodeHUDPosition.TopCenter));
        Assert.Equal((1920 - 372 - 16, 120), Origin(CodeHUDPosition.TopRight));
        Assert.Equal((1920 - 372 - 16, 1032 - 120 - 92), Origin(CodeHUDPosition.BottomRight));
    }

    [Fact]
    public void TheOffsetMovesItAndIsClamped()
    {
        Assert.Equal(1032 - 300 - 92, Origin(CodeHUDPosition.BottomCenter, 300).Y);
        Assert.Equal(1032 - 40 - 92, Origin(CodeHUDPosition.BottomCenter, 0).Y);
        Assert.Equal(1032 - 300 - 92, Origin(CodeHUDPosition.BottomCenter, 9_999).Y);
        Assert.Equal(40, Origin(CodeHUDPosition.TopCenter, -5).Y);
    }

    [Fact]
    public void AMonitorNotAtTheOriginIsRespected()
    {
        var second = new PixelRect(1920, -200, 2560, 1400);
        var point = HudPlacement.Origin(second, Width, Height, CodeHUDPosition.BottomCenter, 120);
        Assert.Equal((1920 + 1280 - 186, -200 + 1400 - 120 - 92), point);
    }

    [Fact]
    public void TheOffsetAndTheSideMarginFollowTheMonitorScale()
    {
        // 150 %: the card is 558 x 138 physical pixels; 120 dip is 180 px and 16 dip is 24 px.
        var point = HudPlacement.Origin(WorkArea, 558, 138, CodeHUDPosition.BottomRight, 120, 1.5);
        Assert.Equal((1920 - 558 - 24, 1032 - 180 - 138), point);
    }

    [Fact]
    public void EveryPositionHasASettingsTitle()
    {
        Assert.Equal(
            ["Bottom center", "Top center", "Top right", "Bottom right"],
            Enum.GetValues<CodeHUDPosition>().OrderBy(position => (int)position).Select(CodeHUDPlacement.Title));
    }
}

public class HudControllerTests
{
    private static HudContent Card(string headline = "482 913") => new() { Kind = HudKind.Code, Source = "Forge, to Nodo", Headline = headline };

    [Fact]
    public void TheCardLeavesByItselfAfterNineSeconds()
    {
        var clock = new ManualClock();
        var hud = new FakeHud();
        using var controller = new HudController(hud, clock);
        controller.Show(Card(), CodeHUDPosition.BottomCenter, 120);
        Assert.True(controller.IsShowing);
        clock.Advance(TimeSpan.FromSeconds(8.9));
        Assert.True(controller.IsShowing);
        clock.Advance(TimeSpan.FromSeconds(0.2));
        Assert.False(controller.IsShowing);
        Assert.Equal(1, hud.Hidden);
    }

    [Fact]
    public void ANewCardReplacesTheOneOnScreenAndRestartsTheTimer()
    {
        var clock = new ManualClock();
        var hud = new FakeHud();
        using var controller = new HudController(hud, clock);
        controller.Show(Card("111 111"), CodeHUDPosition.TopRight, 60);
        clock.Advance(TimeSpan.FromSeconds(6));
        controller.Show(Card("222 222"), CodeHUDPosition.TopRight, 60);
        Assert.Equal(2, hud.Shown.Count);
        Assert.Equal(1, hud.Hidden);
        clock.Advance(TimeSpan.FromSeconds(6));
        Assert.True(controller.IsShowing);
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.False(controller.IsShowing);
    }

    [Fact]
    public void TheButtonRunsTheActionAndClosesTheCard()
    {
        var hud = new FakeHud();
        using var controller = new HudController(hud, new ManualClock());
        var ran = 0;
        controller.Show(Card(), CodeHUDPosition.BottomCenter, 120, action: () => ran++);
        hud.LastAction!();
        Assert.Equal(1, ran);
        Assert.False(controller.IsShowing);
    }

    [Fact]
    public void RepositionMovesTheCardAndKeepsItLonger()
    {
        var clock = new ManualClock();
        var hud = new FakeHud();
        using var controller = new HudController(hud, clock);
        controller.Reposition(CodeHUDPosition.TopCenter, 80, TimeSpan.FromSeconds(3));
        Assert.Empty(hud.Moves);
        controller.Show(Card(), CodeHUDPosition.BottomCenter, 120);
        clock.Advance(TimeSpan.FromSeconds(8));
        controller.Reposition(CodeHUDPosition.TopCenter, 80, TimeSpan.FromSeconds(3));
        Assert.Equal([(CodeHUDPosition.TopCenter, 80.0)], hud.Moves);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(controller.IsShowing);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.False(controller.IsShowing);
    }

    [Fact]
    public void ContentOfEachKindHasItsButton()
    {
        Assert.Equal("Copy Code", Card().ButtonText);
        Assert.Equal("Open Link", new HudContent { Kind = HudKind.Link }.ButtonText);
        Assert.Null(new HudContent { Kind = HudKind.Notice }.ButtonText);
    }
}
