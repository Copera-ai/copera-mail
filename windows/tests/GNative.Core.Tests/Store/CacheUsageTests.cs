using GNative.Core.Model;

namespace GNative.Core.Tests.Store;

public sealed class CacheUsageTests
{
    [Fact]
    public async Task BlobsAndRowsAreCountedPerAccount()
    {
        using var fixture = new Fixture();
        await fixture.PutAsync("a1", 1);
        await fixture.PutAsync("b1", 1, fixture.AccountB.Id);
        await fixture.Store.StoreBodyAsync(fixture.AccountA.Id, "a1", BodyFormat.Full, new byte[1_000]);
        await fixture.Store.StoreBodyAsync(fixture.AccountB.Id, "b1", BodyFormat.Full, new byte[250]);

        var usage = await fixture.Store.GetCacheUsageAsync();
        Assert.Equal([fixture.AccountA.Id, fixture.AccountB.Id], usage.Select(item => item.AccountId));
        Assert.Equal(1_000, usage[0].BlobBytes);
        Assert.Equal(250, usage[1].BlobBytes);
        Assert.True(usage[0].DatabaseBytes > 0 && usage[1].DatabaseBytes > 0);
        Assert.Equal(usage[0].BlobBytes + usage[0].DatabaseBytes, usage[0].TotalBytes);
        Assert.Equal(usage[0], await fixture.Store.GetCacheUsageAsync(fixture.AccountA.Id));
        Assert.Equal(usage[0].BlobBytes + usage[1].BlobBytes, await fixture.Store.GetBlobBytesAsync());
    }

    [Fact]
    public async Task AnEmptyAccountUsesNothingAndRemovingAnAccountClearsIt()
    {
        using var fixture = new Fixture();
        var empty = await fixture.Store.GetCacheUsageAsync(fixture.AccountB.Id);
        Assert.Equal(0, empty.BlobBytes);
        Assert.Equal(0, empty.DatabaseBytes);
        await fixture.PutAsync("a1", 1);
        await fixture.Store.StoreBodyAsync(fixture.AccountA.Id, "a1", BodyFormat.Full, new byte[10]);
        await fixture.Store.RemoveAccountAsync(fixture.AccountA.Id);
        Assert.Equal([fixture.AccountB.Id], (await fixture.Store.GetCacheUsageAsync()).Select(item => item.AccountId));
        Assert.Equal(0, await fixture.Store.GetBlobBytesAsync());
    }
}
