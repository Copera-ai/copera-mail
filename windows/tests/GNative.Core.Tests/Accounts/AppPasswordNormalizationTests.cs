using System.Text.Json;
using GNative.Core.Accounts;
using GNative.Core.Tests.Search;

namespace GNative.Core.Tests.Accounts;

/// <summary>App password normalization (SW-83): only letters and digits survive. The table is shared with the Mac (<c>shared/vectors/app-password.json</c>).</summary>
public class AppPasswordNormalizationTests
{
    [Fact]
    public void SharedVectorsAgree()
    {
        var path = SerializerTests.FindVectors("app-password.json");
        if (path is null)
        {
            return;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var count = 0;
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var name = item.GetProperty("name").GetString()!;
            var input = item.GetProperty("input").GetString()!;
            Assert.True(AppPasswordInput.Normalized(input) == item.GetProperty("normalized").GetString(), name);
            Assert.True(AppPasswordInput.IsComplete(input) == item.GetProperty("complete").GetBoolean(), name);
            Assert.True(AppPasswordCredential.NormalizedPassword(input) == AppPasswordInput.Normalized(input), name);
            count++;
        }

        Assert.True(count >= 15);
    }

    [Fact]
    public void EncodeStoresTheCleanPassword()
    {
        var decoded = AppPasswordCredential.Decode(AppPasswordCredential.Encode("abcd\u200B efgh ijkl mnop\r\n"));
        Assert.Equal("abcdefghijklmnop", decoded);
    }

    [Fact]
    public void OnlyInvisibleCharactersIsEmpty()
    {
        var error = Assert.Throws<AppPasswordException>(() => AppPasswordCredential.Encode("\u200B \uFEFF"));
        Assert.Equal(AppPasswordErrorKind.EmptyPassword, error.Kind);
    }
}
