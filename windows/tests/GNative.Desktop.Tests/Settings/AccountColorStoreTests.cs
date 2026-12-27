using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Design;
using GNative.Desktop.Settings;

namespace GNative.Desktop.Tests.Settings;

// Ported from Tests/GNDesignTests/AccountColorStoreTests.swift (the store of the colours Settings edits).
public class AccountColorStoreTests
{
    [Fact]
    public void NewAccountsGetDistinctRandomFreeColours()
    {
        var store = new AccountColorStore(new MemoryPreferencesBackend(), new Random(5));
        var seen = new HashSet<AccountTint>();
        for (var index = 0; index < 16; index++)
        {
            seen.Add(store.EnsureTint(new AccountId($"a{index}")));
        }

        // 16 accounts, 16 colours: every pick was among the free ones, so all are distinct.
        Assert.Equal(16, seen.Count);
        // Idempotent.
        Assert.Equal(store.Tint(new AccountId("a0")), store.EnsureTint(new AccountId("a0")));
        // A 17th account falls back to any colour.
        Assert.Contains(store.EnsureTint(new AccountId("extra")), AccountPalette.Entries.Select(entry => entry.Tint));
    }

    [Fact]
    public void ARemovedColourBecomesFreeAgain()
    {
        var store = new AccountColorStore(new MemoryPreferencesBackend(), new Random(3));
        for (var index = 0; index < 15; index++)
        {
            store.EnsureTint(new AccountId($"a{index}"));
        }

        var freed = store.Tint(new AccountId("a4")) ?? throw new InvalidOperationException("no tint");
        store.RemoveTint(new AccountId("a4"));
        var free = AccountPalette.Free(store.Colors.Values);
        Assert.Equal(2, free.Count);
        Assert.Contains(freed, free);
        Assert.Contains(store.EnsureTint(new AccountId("new")), free);
    }

    [Fact]
    public void PersistsUnderTheDocumentedKey()
    {
        var backend = new MemoryPreferencesBackend();
        var store = new AccountColorStore(backend);
        store.EnsureTint(new AccountId("a1"));
        store.SetCustomColor("#336699", new AccountId("a2"));

        var stored = backend.Read("gn.pref.account-colors") ?? throw new InvalidOperationException("nothing stored");
        Assert.Contains("\"a1\":\"#", stored, StringComparison.Ordinal);
        Assert.Contains("\"a2\":\"#", stored, StringComparison.Ordinal);

        var reloaded = new AccountColorStore(backend);
        Assert.Equal(store.Tint(new AccountId("a1")), reloaded.Tint(new AccountId("a1")));
        Assert.Equal(store.Tint(new AccountId("a2")), reloaded.Tint(new AccountId("a2")));
        Assert.Null(reloaded.Tint(new AccountId("missing")));
    }

    [Fact]
    public void CustomColourStoresAPassingPair()
    {
        var store = new AccountColorStore(new MemoryPreferencesBackend());
        var tint = store.SetCustomColor("#FFEE00", new AccountId("a1")) ?? throw new InvalidOperationException("no tint");
        Assert.True(AccountContrast.ReportFor(tint).Passes);
        Assert.Null(store.SetCustomColor("bad", new AccountId("a1")));
        Assert.Equal(tint, store.Tint(new AccountId("a1")));
    }

    [Theory]
    [InlineData("#3FA7D6")]
    [InlineData("#000000")]
    [InlineData("#FFFFFF")]
    [InlineData("#808080")]
    [InlineData("#FF0000")]
    public void EveryCustomColourDerivesAPassingPairInBothThemes(string hex)
    {
        var tint = CustomTint.Derive(hex) ?? throw new InvalidOperationException("no tint");
        Assert.True(AccountContrast.ReportFor(tint).Passes, hex);
    }

    [Fact]
    public void IgnoresCorruptStoredValues()
    {
        var backend = new MemoryPreferencesBackend();
        backend.Write("gn.pref.account-colors", """{"a1":"garbage","a2":"#FF6A4D|#D83B1E"}""");
        var store = new AccountColorStore(backend);
        Assert.Null(store.Tint(new AccountId("a1")));
        Assert.Equal("#FF6A4D", store.Tint(new AccountId("a2"))?.DarkHex);
        backend.Write("gn.pref.account-colors", "not json at all");
        Assert.Empty(new AccountColorStore(backend).Colors);
    }

    [Fact]
    public void AChangeIsAnnounced()
    {
        var store = new AccountColorStore(new MemoryPreferencesBackend());
        var count = 0;
        store.Changed += (_, _) => count++;
        store.EnsureTint(new AccountId("a"));
        store.RemoveTint(new AccountId("a"));
        store.RemoveTint(new AccountId("a"));
        Assert.Equal(2, count);
    }
}

public class AccountColorStoreGuardTests
{
    [Fact]
    public void ADefaultAccountIdNeverGetsAnEntry()
    {
        var backend = new MemoryPreferencesBackend();
        var store = new AccountColorStore(backend);
        var tint = store.EnsureTint(default);
        Assert.NotNull(tint);
        Assert.Empty(store.Colors);
        Assert.Null(backend.Read(AccountColorStore.StorageKey));
        Assert.Throws<ArgumentException>(() => store.SetTint(tint, default));
        Assert.Throws<ArgumentException>(() => store.SetTint(tint, new AccountId(" ")));
        Assert.Null(store.SetCustomColor("#336699", default));
        Assert.Empty(store.Colors);
    }

    [Fact]
    public void ABlankKeyAlreadyOnDiskIsDroppedAndRewritten()
    {
        var backend = new MemoryPreferencesBackend();
        backend.Write(AccountColorStore.StorageKey, "{\"\":\"#112233|#445566\",\"a1\":\"#112233|#445566\"}");
        var store = new AccountColorStore(backend);
        Assert.Equal([new AccountId("a1")], store.Colors.Keys);
        Assert.DoesNotContain("\"\":", backend.Read(AccountColorStore.StorageKey), StringComparison.Ordinal);
    }

    [Fact]
    public void RemovingAnAccountDropsItsEntryFromStorage()
    {
        var backend = new MemoryPreferencesBackend();
        var store = new AccountColorStore(backend);
        _ = store.EnsureTint(new AccountId("a1"));
        _ = store.EnsureTint(new AccountId("a2"));
        store.RemoveTint(new AccountId("a1"));
        var stored = backend.Read(AccountColorStore.StorageKey);
        Assert.DoesNotContain("\"a1\"", stored, StringComparison.Ordinal);
        Assert.Contains("\"a2\"", stored, StringComparison.Ordinal);
    }

    [Fact]
    public void RetainDropsTheColoursOfAccountsThatAreGone()
    {
        var backend = new MemoryPreferencesBackend();
        var store = new AccountColorStore(backend);
        _ = store.EnsureTint(new AccountId("a1"));
        _ = store.EnsureTint(new AccountId("a2"));
        store.Retain([new AccountId("a2")]);
        Assert.Equal([new AccountId("a2")], store.Colors.Keys);
        Assert.DoesNotContain("\"a1\"", backend.Read(AccountColorStore.StorageKey), StringComparison.Ordinal);
    }
}

public class ThreadColourModelTests
{
    [Fact]
    public void ThePaletteHasSixteenColoursAndSelectingOneSticks()
    {
        var harness = new SettingsHarness();
        var colour = new ThreadColourModel(harness.Model, SettingsHarness.Nodo);
        Assert.Equal(16, ThreadColourModel.Palette.Count);
        colour.Select(ThreadColourModel.Palette[2]);
        Assert.Equal("Amber", colour.PaletteName);
        Assert.Equal("Amber", colour.Title);
        Assert.Equal(ThreadColourModel.Palette[2].Tint, harness.Colors.Tint(SettingsHarness.Nodo));
        Assert.Equal("#F5B83D dark", colour.DarkLine);
        Assert.Equal("#9E6C14 light", colour.LightLine);
    }

    [Fact]
    public void TheHueStripAndTheHexFollowEachOther()
    {
        var colour = new ThreadColourModel(new SettingsHarness().Model, SettingsHarness.Nodo);
        colour.SetHue(120);
        Assert.Equal(HexColor.FromHue(120), colour.Hex);
        Assert.True(colour.HexIsValid);
        colour.SetHex("#FF0000");
        Assert.Equal(0, colour.Hue, 1);
        colour.SetHex("#zz");
        Assert.False(colour.HexIsValid);
        Assert.Equal(0, colour.Hue, 1);
        colour.SetHue(999);
        Assert.Equal(360, colour.Hue);
    }

    [Fact]
    public void UseColourStoresACustomPairAndTheTitleSaysCustom()
    {
        var harness = new SettingsHarness();
        var colour = new ThreadColourModel(harness.Model, SettingsHarness.Nodo);
        colour.SetHex("#3fa7d6");
        Assert.True(colour.UseColour());
        Assert.Null(colour.PaletteName);
        Assert.Equal("Custom", colour.Title);
        colour.SetHex("nope");
        Assert.False(colour.UseColour());
    }
}
