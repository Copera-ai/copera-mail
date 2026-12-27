using System.Security.Cryptography;
using System.Text;
using GNative.Core.Accounts;
using GNative.Desktop.Auth;
using GNative.Desktop.Diagnostics;

namespace GNative.Desktop.Tests.Auth;

public sealed class FileAppPasswordStoreTests : IDisposable
{
    // A fictitious value that looks like an app password; the real ones never appear in tests.
    private const string Fake = "abcd efgh ijkl mnop";
    private const string FakeNormalized = "abcdefghijklmnop";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gn-credentials-" + Guid.NewGuid().ToString("N"));

    /// <summary>A reversible stand-in for DPAPI: the bytes are reversed behind a marker, so plain text never appears in the file.</summary>
    private sealed class ReversingProtector : ISecretProtector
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

    private FileAppPasswordStore Store() => new(_directory, new ReversingProtector());

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void RoundTripsWithoutSpacesAndNeverWritesPlainText()
    {
        var store = Store();
        store.Save("Ana@Example.test", Fake);
        var file = Path.Combine(_directory, "ana@example.test.bin");
        Assert.True(File.Exists(file));
        var text = Encoding.UTF8.GetString(File.ReadAllBytes(file));
        Assert.DoesNotContain(FakeNormalized, text, StringComparison.Ordinal);
        Assert.Equal(FakeNormalized, store.Load(" ana@example.test "));
    }

    [Fact]
    public void ALoadOfAnUnknownAccountIsNull() => Assert.Null(Store().Load("nobody@example.test"));

    [Fact]
    public void SavingAgainReplacesTheFileAndLeavesNoTemporaryFiles()
    {
        var store = Store();
        store.Save("a@example.test", "aaaaaaaaaaaaaaaa");
        store.Save("a@example.test", "bbbbbbbbbbbbbbbb");
        Assert.Equal("bbbbbbbbbbbbbbbb", store.Load("a@example.test"));
        Assert.Equal([Path.Combine(_directory, "a@example.test.bin")], Directory.GetFiles(_directory));
    }

    [Fact]
    public void DeleteRemovesTheFileAndIsQuietWhenThereIsNone()
    {
        var store = Store();
        store.Save("a@example.test", Fake);
        store.Delete("a@example.test");
        Assert.Null(store.Load("a@example.test"));
        store.Delete("a@example.test");
        store.Delete("never@example.test");
    }

    [Fact]
    public void AccountsHaveTheirOwnFiles()
    {
        var store = Store();
        store.Save("a@example.test", "aaaaaaaaaaaaaaaa");
        store.Save("b@example.test", "bbbbbbbbbbbbbbbb");
        store.Delete("a@example.test");
        Assert.Null(store.Load("a@example.test"));
        Assert.Equal("bbbbbbbbbbbbbbbb", store.Load("b@example.test"));
    }

    [Fact]
    public void ADamagedOrForeignFileIsACorruptCredential()
    {
        var store = Store();
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(Path.Combine(_directory, "a@example.test.bin"), "garbage"u8.ToArray());
        Assert.Equal(AppPasswordErrorKind.Corrupt, Assert.Throws<AppPasswordException>(() => store.Load("a@example.test")).Kind);

        File.WriteAllBytes(Path.Combine(_directory, "b@example.test.bin"), new ReversingProtector().Protect("not json"u8.ToArray()));
        Assert.Equal(AppPasswordErrorKind.Corrupt, Assert.Throws<AppPasswordException>(() => store.Load("b@example.test")).Kind);
    }

    [Fact]
    public void AnEmptyPasswordIsRefusedAndNothingIsWritten()
    {
        var store = Store();
        Assert.Equal(AppPasswordErrorKind.EmptyPassword, Assert.Throws<AppPasswordException>(() => store.Save("a@example.test", "  \t ")).Kind);
        Assert.False(Directory.Exists(_directory) && Directory.GetFiles(_directory).Length > 0);
    }

    [Theory]
    [InlineData("../../evil@example.test")]
    [InlineData("a/b@example.test")]
    [InlineData("a\\b@example.test")]
    [InlineData("a:b*c?@example.test")]
    public void FileNamesCannotEscapeTheCredentialFolder(string account)
    {
        var store = Store();
        var path = store.PathFor(account);
        Assert.Equal(Path.GetFullPath(_directory), Path.GetDirectoryName(Path.GetFullPath(path)));
        store.Save(account, Fake);
        Assert.Equal(FakeNormalized, store.Load(account));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public void TheAppStoreLivesUnderTheDataFolderOnWindowsOnly()
    {
        var paths = new AppPaths(_directory);
        if (OperatingSystem.IsWindows())
        {
            var store = FileAppPasswordStore.ForCurrentUser(paths);
            Assert.Equal(Path.Combine(_directory, "credentials", "a@example.test.bin"), store.PathFor("a@example.test"));
        }
        else
        {
            Assert.Throws<PlatformNotSupportedException>(() => FileAppPasswordStore.ForCurrentUser(paths));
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

        var protector = new DpapiSecretProtector();
        var plain = "{\"fictitious\":true}"u8.ToArray();
        var sealedBytes = protector.Protect(plain);
        Assert.NotEqual(plain, sealedBytes);
        Assert.Equal(plain, protector.Unprotect(sealedBytes));
        var store = new FileAppPasswordStore(_directory, protector);
        store.Save("a@example.test", Fake);
        Assert.Equal(FakeNormalized, store.Load("a@example.test"));
        Assert.Throws<AppPasswordException>(() =>
        {
            File.WriteAllBytes(store.PathFor("b@example.test"), plain);
            _ = store.Load("b@example.test");
        });
    }
}

public class AppPasswordFormatTests
{
    [Fact]
    public void TheWireFormatIsTheMacOne()
    {
        var json = Encoding.UTF8.GetString(AppPasswordCredential.Encode("abcd efgh ijkl mnop"));
        Assert.Equal("{\"kind\":\"appPassword\",\"password\":\"abcdefghijklmnop\",\"version\":2}", json);
        Assert.Equal("abcdefghijklmnop", AppPasswordCredential.Decode(Encoding.UTF8.GetBytes(json)));
    }

    [Theory]
    [InlineData("{\"version\":1,\"kind\":\"appPassword\",\"password\":\"x\"}")]
    [InlineData("{\"version\":2,\"kind\":\"token\",\"password\":\"x\"}")]
    [InlineData("{\"version\":2,\"kind\":\"appPassword\",\"password\":\"\"}")]
    [InlineData("{\"version\":2,\"kind\":\"appPassword\"}")]
    [InlineData("[1]")]
    [InlineData("nope")]
    public void ADocumentThatIsNotVersion2IsCorrupt(string json) =>
        Assert.Equal(AppPasswordErrorKind.Corrupt, Assert.Throws<AppPasswordException>(() => AppPasswordCredential.Decode(Encoding.UTF8.GetBytes(json))).Kind);

    [Fact]
    public void TheInMemoryStoreExercisesTheSameFormat()
    {
        var store = new InMemoryAppPasswordStore();
        store.Save(" Ana@Example.test ", "abcd efgh ijkl mnop");
        Assert.Equal("abcdefghijklmnop", store.Load("ana@example.test"));
        Assert.Contains("appPassword", Encoding.UTF8.GetString(store.RawValue("ANA@example.test")!), StringComparison.Ordinal);
        store.Delete("ana@example.test");
        Assert.Null(store.Load("ana@example.test"));
        store.SetRaw("ana@example.test", "broken"u8.ToArray());
        Assert.Equal(AppPasswordErrorKind.Corrupt, Assert.Throws<AppPasswordException>(() => store.Load("ana@example.test")).Kind);
    }

    [Theory]
    [InlineData("abcd efgh ijkl mnop", true)]
    [InlineData("abcdefghijklmnop", true)]
    [InlineData("abcd efgh ijkl mno", false)]
    [InlineData("", false)]
    public void ApasswordIsCompleteWhenItHasSixteenLettersAfterTheSpaces(string password, bool complete) =>
        Assert.Equal(complete, AppPasswordInput.IsComplete(password));

    [Theory]
    [InlineData("ana@example.test", true)]
    [InlineData("  Ana@Example.test ", true)]
    [InlineData("ana@example", false)]
    [InlineData("@example.test", false)]
    [InlineData("a b@example.test", false)]
    [InlineData("ana@.test", false)]
    [InlineData("a@b@example.test", false)]
    public void PlausibleAddresses(string email, bool plausible) => Assert.Equal(plausible, AppPasswordInput.IsPlausibleEmail(email));

    [Theory]
    [InlineData("ana@gmail.com", false)]
    [InlineData("ana@GoogleMail.com", false)]
    [InlineData("ana@nodo.example", true)]
    [InlineData("nonsense", false)]
    public void WorkspaceIsACustomDomain(string email, bool workspace) => Assert.Equal(workspace, AppPasswordInput.IsWorkspace(email));

    [Fact]
    public void TheDisplayNameIsTheCapitalisedLocalPart() => Assert.Equal("Ana.test", AppPasswordInput.DisplayName(" ANA.test@Example.test "));
}
