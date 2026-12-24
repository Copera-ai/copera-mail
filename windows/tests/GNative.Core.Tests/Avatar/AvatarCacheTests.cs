using GNative.Core.Avatar;
namespace GNative.Core.Tests.Avatar;

// Ported from Tests/GNAvatarTests/AvatarUnitTests.swift (AvatarCacheTests).
public class AvatarCacheTests
{
    [Fact]
    public void HitsMissesAndTtl()
    {
        using var temp = new TempDirectory();
        var cache = new AvatarCache(temp.Path);
        Assert.Null(cache.Get("favicon", "github.com"));
        byte[] png = [0x89, 0x50, 0x4E, 0x47];
        cache.PutHit("favicon", "github.com", new CacheHit("https://github.com/a.png", "png", png), now: 1000);
        var record = cache.Get("favicon", "github.com");
        Assert.NotNull(record);
        Assert.True(record.IsFresh(1000 + AvatarCache.HitTtl - 1));
        Assert.False(record.IsFresh(1000 + AvatarCache.HitTtl));
        var image = cache.LookupImage("favicon", "github.com");
        Assert.NotNull(image);
        Assert.Equal(png, File.ReadAllBytes(image));
        // A miss does not erase an existing image.
        cache.PutMiss("favicon", "github.com", null, now: 5000);
        Assert.NotNull(cache.LookupImage("favicon", "github.com"));
        // A new miss lasts one day.
        cache.PutMiss("favicon", "x.org", null, now: 0);
        var miss = cache.Get("favicon", "x.org");
        Assert.NotNull(miss);
        Assert.True(miss.IsFresh(AvatarCache.MissTtl - 1));
        Assert.False(miss.IsFresh(AvatarCache.MissTtl));
        Assert.Null(cache.LookupImage("favicon", "x.org"));
        // A new extension removes the old file.
        cache.PutHit("favicon", "github.com", new CacheHit("u", "ico", new byte[] { 0, 0, 1, 0, 1, 0, 1 }), now: 9);
        var files = Directory.GetFiles(Path.Combine(temp.Path, "favicon")).Select(Path.GetFileName).ToList();
        Assert.DoesNotContain(files, name => name!.EndsWith(".png", StringComparison.Ordinal));
        Assert.DoesNotContain(files, name => name!.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public void StemsAreSafe()
    {
        var stem = AvatarCache.Stem("../../etc/passwd@evil.com");
        Assert.DoesNotContain('/', stem);
        Assert.DoesNotContain('\\', stem);
        Assert.True(stem.Length < 70, stem);
        Assert.NotEqual(AvatarCache.Stem("a@b.com"), AvatarCache.Stem("a@b.co"));
    }

    [Fact]
    public void StemMatchesTheSwiftFileNames()
    {
        // FNV-1a 64 over UTF-8, computed independently of both implementations.
        Assert.Equal("a_b.com-7568637cc83ef8d9", AvatarCache.Stem("a@b.com"));
        Assert.Equal("github.com-6b1bf3dbc7755d59", AvatarCache.Stem("github.com"));
    }

    [Fact]
    public void CorruptRecordIsAMiss()
    {
        using var temp = new TempDirectory();
        var cache = new AvatarCache(temp.Path);
        cache.PutMiss("bimi", "example.com", null, now: 1);
        var path = Path.Combine(temp.Path, "bimi", AvatarCache.Stem("example.com") + ".json");
        File.WriteAllText(path, "{ not json");
        Assert.Null(cache.Get("bimi", "example.com"));
        // A record whose subject does not match (a file name collision) is not trusted either.
        cache.PutMiss("bimi", "other.com", null, now: 1);
        File.Copy(Path.Combine(temp.Path, "bimi", AvatarCache.Stem("other.com") + ".json"), path, overwrite: true);
        Assert.Null(cache.Get("bimi", "example.com"));
    }
}
