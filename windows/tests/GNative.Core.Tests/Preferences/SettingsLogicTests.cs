using GNative.Core.Preferences;

namespace GNative.Core.Tests.Preferences;

// Ported from Tests/GNCoreTests/Preferences/SettingsLogicTests.swift (the preference-store test is in PreferencesStoreTests).
public class SettingsLogicTests
{
    [Fact]
    public void HexIsNormalizedOrRejected()
    {
        Assert.Equal("#3FA7D6", HexColor.Normalize("#3fa7d6"));
        Assert.Equal("#3FA7D6", HexColor.Normalize("3FA7D6"));
        Assert.Equal("#33FFAA", HexColor.Normalize(" #3fa "));
        foreach (var bad in new[] { "", "#", "#12", "#12345", "#1234567", "zzzzzz", "#12 456", "#ÅÅÅÅÅÅ" })
        {
            Assert.Null(HexColor.Normalize(bad));
        }

        Assert.True(HexColor.IsValid("#000000") && !HexColor.IsValid("#00000g"));
    }

    [Fact]
    public void HueRoundTripsThroughTheStrip()
    {
        Assert.Equal(HexColor.FromHue(0), HexColor.FromHue(360));
        for (var degrees = 0.0; degrees < 360; degrees += 20)
        {
            var hex = HexColor.FromHue(degrees);
            Assert.True(HexColor.IsValid(hex));
            var back = HexColor.Hue(hex) ?? throw new InvalidOperationException("no hue");
            var gap = Math.Min(Math.Abs(back - degrees), 360 - Math.Abs(back - degrees));
            Assert.True(gap < 1.5, $"{degrees} -> {hex} -> {back}");
        }

        Assert.Equal(0, HexColor.Hue("#808080"));
        Assert.Null(HexColor.Hue("nope"));
    }

    [Fact]
    public void ByteTextAndShares()
    {
        Assert.Equal("900 MB", ByteText.Text(900_000_000));
        Assert.Equal("1.8 GB", ByteText.Text(1_800_000_000));
        Assert.Equal("2 KB", ByteText.Text(2_000));
        Assert.Equal("12 B", ByteText.Text(12));
        Assert.Equal("0 B", ByteText.Text(-5));
        var shares = ByteText.Shares([900, 700, 200]);
        Assert.True(shares.Sum() > 0.999 && shares[0] == 0.5);
        Assert.Equal([0.0, 0.0], ByteText.Shares([0, 0]));
    }
}
