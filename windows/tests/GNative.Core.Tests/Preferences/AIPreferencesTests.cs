using GNative.Core.Preferences;

namespace GNative.Core.Tests.Preferences;

// Ported from Tests/GNCoreTests/Preferences/AIPreferencesTests.swift.
public class AIPreferencesTests
{
    [Fact]
    public void OldSavedAISettingsStillDecodeAndTheNewOnesRoundTrip()
    {
        const string old = """{"enabled":true,"provider":"codex","model":"m","writingInstructions":"","compatibleBaseURL":""}""";
        var decoded = TolerantCoding.Decode(new AIPreferences(), old);
        Assert.True(decoded.Speed == AISpeed.Standard && decoded.Effort == AIEffortChoice.Default && decoded.Provider == AIProvider.Codex);
        var changed = decoded with { Speed = AISpeed.Fast, Effort = AIEffortChoice.Xhigh };
        var again = TolerantCoding.Decode(new AIPreferences(), TolerantCoding.Encode(changed));
        Assert.Equal(changed, again);
    }
}
