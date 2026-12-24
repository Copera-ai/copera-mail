using System.Text;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Tests.Store;

public sealed class BlobTests
{
    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static int FilesOnDisk(MailStore store) => Directory.GetFiles(store.BlobDirectory).Length;

    [Fact]
    public async Task BodiesRoundTripAndReplace()
    {
        using var fixture = new Fixture();
        await fixture.PutAsync("m1", 1);
        var store = fixture.Store;
        var a = fixture.AccountA.Id;
        Assert.Null(await store.GetBodyAsync(a, "m1", BodyFormat.Full));
        await store.StoreBodyAsync(a, "m1", BodyFormat.Full, Bytes("v1"));
        await store.StoreBodyAsync(a, "m1", BodyFormat.Full, Bytes("version two"));
        Assert.Equal(Bytes("version two"), await store.GetBodyAsync(a, "m1", BodyFormat.Full));
        Assert.Null(await store.GetBodyAsync(a, "m1", BodyFormat.Raw));
        Assert.Equal(11, await store.GetBlobBytesAsync());
        Assert.Equal(1, FilesOnDisk(store));
        await Fixture.AssertStoreErrorAsync(
            StoreErrorKind.NotFound, "message nope", () => store.StoreBodyAsync(a, "nope", BodyFormat.Raw, Array.Empty<byte>()));
    }

    [Fact]
    public async Task AttachmentContentIsCachedPerPart()
    {
        using var fixture = new Fixture();
        var a = fixture.AccountA.Id;
        var part = new Attachment("2", "att-1", "f.txt", size: 3);
        await fixture.Store.UpsertThreadAsync(a, "t1", [fixture.Message("m1", "t1", 1, attachments: [part])]);
        await fixture.Store.StoreAttachmentDataAsync(a, "m1", "2", Bytes("abc"));
        Assert.Equal(Bytes("abc"), await fixture.Store.GetAttachmentDataAsync(a, "m1", "2"));
        // Re-syncing the message keeps the downloaded content.
        await fixture.Store.UpsertThreadAsync(a, "t1", [fixture.Message("m1", "t1", 1, attachments: [part])]);
        Assert.NotNull(await fixture.Store.GetAttachmentDataAsync(a, "m1", "2"));
        await Fixture.AssertStoreErrorAsync(
            StoreErrorKind.NotFound, "attachment 9 of m1", () => fixture.Store.StoreAttachmentDataAsync(a, "m1", "9", Array.Empty<byte>()));
    }

    [Fact]
    public async Task EvictionIsLeastRecentlyUsedAndKeepsMessages()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        var a = fixture.AccountA.Id;
        foreach (var id in new[] { "m1", "m2", "m3" })
        {
            await fixture.PutAsync(id, 1);
            await store.StoreBodyAsync(a, id, BodyFormat.Full, Enumerable.Repeat((byte)1, 100).ToArray());
        }

        // Reading m1 makes m2 the oldest.
        _ = await store.GetBodyAsync(a, "m1", BodyFormat.Full);
        Assert.Equal(1, await store.EvictBlobsAsync(200));
        Assert.Null(await store.GetBodyAsync(a, "m2", BodyFormat.Full));
        Assert.NotNull(await store.GetBodyAsync(a, "m1", BodyFormat.Full));
        Assert.NotNull(await store.GetBodyAsync(a, "m3", BodyFormat.Full));
        Assert.Equal(200, await store.GetBlobBytesAsync());
        Assert.Equal(2, FilesOnDisk(store));
        Assert.NotNull(await store.GetMessageAsync(a, "m2"));
    }

    [Fact]
    public async Task RemovingAccountAndMessagesUnlinksFiles()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        await fixture.PutAsync("a1", 1);
        await fixture.PutAsync("b1", 1, fixture.AccountB.Id);
        await store.StoreBodyAsync(fixture.AccountA.Id, "a1", BodyFormat.Raw, Bytes("aaa"));
        await store.StoreBodyAsync(fixture.AccountB.Id, "b1", BodyFormat.Raw, Bytes("bbb"));
        Assert.Equal(2, FilesOnDisk(store));
        await store.DeleteMessagesAsync(fixture.AccountA.Id, ["a1"]);
        Assert.Equal(1, FilesOnDisk(store));
        await store.RemoveAccountAsync(fixture.AccountB.Id);
        Assert.Equal(0, FilesOnDisk(store));
        Assert.Equal(0, await store.GetBlobBytesAsync());
    }

    [Fact]
    public async Task StoringABodyNeverScansTheBlobFolder()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        await fixture.PutAsync("m1", 1);
        var orphan = Path.Combine(store.BlobDirectory, "999998");
        await File.WriteAllBytesAsync(orphan, Bytes("junk"));
        await store.StoreBodyAsync(fixture.AccountA.Id, "m1", BodyFormat.Full, Bytes("x"));
        // The scan for leftovers is the full purge's job (eviction, account removal), not every write's.
        Assert.True(File.Exists(orphan));
        await store.PurgeBlobTrashAsync();
        Assert.False(File.Exists(orphan));
    }

    [Fact]
    public async Task AMissingFileHealsTheRowAndOrphanFilesArePurged()
    {
        using var fixture = new Fixture();
        var store = fixture.Store;
        await fixture.PutAsync("m1", 1);
        await store.StoreBodyAsync(fixture.AccountA.Id, "m1", BodyFormat.Full, Bytes("x"));
        var orphan = Path.Combine(store.BlobDirectory, "999999");
        await File.WriteAllBytesAsync(orphan, Bytes("junk"));
        await store.PurgeBlobTrashAsync();
        Assert.False(File.Exists(orphan));
        foreach (var file in Directory.GetFiles(store.BlobDirectory))
        {
            File.Delete(file);
        }

        Assert.Null(await store.GetBodyAsync(fixture.AccountA.Id, "m1", BodyFormat.Full));
        Assert.Equal(0, await store.GetBlobBytesAsync());
    }
}
