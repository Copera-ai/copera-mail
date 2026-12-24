using System.Security.Cryptography;
using System.Text;
using GNative.Core.Auth;
using GNative.Desktop.Auth;
using GNative.Desktop.Diagnostics;

namespace GNative.Desktop.Tests.Auth;

public sealed class FileTokenStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gn-tokens-" + Guid.NewGuid().ToString("N"));

    /// <summary>A reversible stand-in for DPAPI: the bytes are reversed behind a marker, so plain text never appears in the file.</summary>
    private sealed class ReversingProtector : ITokenProtector
    {
        private static readonly byte[] Marker = "FAKE"u8.ToArray();

        public byte[] Protect(byte[] plain) => [.. Marker, .. plain.Reverse()];

        public byte[] Unprotect(byte[] protectedData)
        {
            if (!protectedData.AsSpan().StartsWith(Marker))
            {
                throw new CryptographicException("not protected for this user");
            }

            return protectedData.Skip(Marker.Length).Reverse().ToArray();
        }
    }

    private FileTokenStore Store() => new(_directory, new ReversingProtector());

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void RoundTripsAndNeverWritesPlainText()
    {
        var store = Store();
        store.Save("Ana@Example.test", new StoredCredential("refresh-secret", ["openid"]));
        var file = Path.Combine(_directory, "ana@example.test.bin");
        Assert.True(File.Exists(file));
        Assert.DoesNotContain("refresh-secret", Encoding.UTF8.GetString(File.ReadAllBytes(file)), StringComparison.Ordinal);
        var loaded = store.Load(" ana@example.test ");
        Assert.Equal("refresh-secret", loaded?.RefreshToken);
        Assert.Equal(["openid"], loaded?.Scopes);
    }

    [Fact]
    public void ALoadOfAnUnknownAccountIsNull() => Assert.Null(Store().Load("nobody@example.test"));

    [Fact]
    public void SavingAgainReplacesTheFileAndLeavesNoTemporaryFiles()
    {
        var store = Store();
        store.Save("a@example.test", new StoredCredential("one", []));
        store.Save("a@example.test", new StoredCredential("two", []));
        Assert.Equal("two", store.Load("a@example.test")?.RefreshToken);
        Assert.Equal([Path.Combine(_directory, "a@example.test.bin")], Directory.GetFiles(_directory));
    }

    [Fact]
    public void DeleteRemovesTheFileAndIsQuietWhenThereIsNone()
    {
        var store = Store();
        store.Save("a@example.test", new StoredCredential("one", []));
        store.Delete("a@example.test");
        Assert.Null(store.Load("a@example.test"));
        store.Delete("a@example.test");
        store.Delete("never@example.test");
    }

    [Fact]
    public void AccountsHaveTheirOwnFiles()
    {
        var store = Store();
        store.Save("a@example.test", new StoredCredential("one", []));
        store.Save("b@example.test", new StoredCredential("two", []));
        store.Delete("a@example.test");
        Assert.Null(store.Load("a@example.test"));
        Assert.Equal("two", store.Load("b@example.test")?.RefreshToken);
    }

    [Fact]
    public void ADamagedOrForeignFileIsACorruptCredential()
    {
        var store = Store();
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(Path.Combine(_directory, "a@example.test.bin"), "garbage"u8.ToArray());
        Assert.Equal(StoreErrorKind.Corrupt, Assert.Throws<StoreException>(() => store.Load("a@example.test")).Kind);

        File.WriteAllBytes(Path.Combine(_directory, "b@example.test.bin"), new ReversingProtector().Protect("not json"u8.ToArray()));
        Assert.Equal(StoreErrorKind.Corrupt, Assert.Throws<StoreException>(() => store.Load("b@example.test")).Kind);
    }

    [Theory]
    [InlineData("../../evil@example.test")]
    [InlineData("a/b@example.test")]
    [InlineData("a\\b@example.test")]
    [InlineData("a:b*c?@example.test")]
    public void FileNamesCannotEscapeTheTokenFolder(string account)
    {
        var store = Store();
        var path = store.PathFor(account);
        Assert.Equal(Path.GetFullPath(_directory), Path.GetDirectoryName(Path.GetFullPath(path)));
        store.Save(account, new StoredCredential("x", []));
        Assert.Equal("x", store.Load(account)?.RefreshToken);
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public void TheAppStoreLivesUnderTheDataFolderOnWindowsOnly()
    {
        var paths = new AppPaths(_directory);
        if (OperatingSystem.IsWindows())
        {
            var store = FileTokenStore.ForCurrentUser(paths);
            Assert.Equal(Path.Combine(_directory, "tokens", "a@example.test.bin"), store.PathFor("a@example.test"));
        }
        else
        {
            Assert.Throws<PlatformNotSupportedException>(() => FileTokenStore.ForCurrentUser(paths));
        }
    }

    [Fact]
    public void DpapiRoundTripsForTheCurrentUser()
    {
        // The only test that touches DPAPI: it runs on the Windows machine, and is skipped (returns) on macOS.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var protector = new DpapiTokenProtector();
        var plain = "{\"refresh_token\":\"fictitious\"}"u8.ToArray();
        var sealedBytes = protector.Protect(plain);
        Assert.NotEqual(plain, sealedBytes);
        Assert.Equal(plain, protector.Unprotect(sealedBytes));
        var store = new FileTokenStore(_directory, protector);
        store.Save("a@example.test", new StoredCredential("fictitious", ["openid"]));
        Assert.Equal("fictitious", store.Load("a@example.test")?.RefreshToken);
        Assert.Throws<StoreException>(() =>
        {
            File.WriteAllBytes(store.PathFor("b@example.test"), plain);
            store.Load("b@example.test");
        });
    }

    [Fact]
    public async Task OnlyWebAddressesAreOpenedInTheBrowser()
    {
        Assert.True(SystemBrowser.IsOpenable(new Uri("https://accounts.example.test/o/oauth2/v2/auth?x=1")));
        Assert.True(SystemBrowser.IsOpenable(new Uri("http://127.0.0.1:1/auth")));
        Assert.False(SystemBrowser.IsOpenable(new Uri("file:///C:/Windows/System32/calc.exe")));
        Assert.False(SystemBrowser.IsOpenable(new Uri("ms-settings:privacy")));
        await Assert.ThrowsAsync<ArgumentException>(() => SystemBrowser.OpenAsync(new Uri("file:///tmp/x")));
    }
}
