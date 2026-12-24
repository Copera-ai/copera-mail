using System.Text;
using GNative.Core.Auth;
using static GNative.Core.Tests.Auth.AuthTestSupport;

namespace GNative.Core.Tests.Auth;

/// <summary>Ports the <c>PKCE</c>, <c>Token store</c> and <c>OAuth client</c> suites of <c>PKCEAndStoreTests.swift</c>.</summary>
public class PkceTests
{
    [Fact]
    public void MatchesTheRfc7636Vector()
    {
        var pkce = new Pkce("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk");
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", pkce.Challenge);
    }

    [Fact]
    public void GeneratesUniqueUnpaddedVerifiers()
    {
        var first = Pkce.Generate();
        var second = Pkce.Generate();
        Assert.NotEqual(first.Verifier, second.Verifier);
        Assert.Equal(43, first.Verifier.Length);
        Assert.DoesNotContain('=', first.Verifier);
        Assert.Equal(first.Challenge, Pkce.ChallengeFor(first.Verifier));
        Assert.Equal(32, Pkce.RandomToken(24).Length);
    }
}

public class TokenStoreTests
{
    [Fact]
    public void CredentialJsonHasTheContractFormat()
    {
        var credential = new StoredCredential("r-1", ["openid", "email"]);
        var json = Encoding.UTF8.GetString(credential.Encode());
        Assert.Equal("{\"refresh_token\":\"r-1\",\"scopes\":[\"openid\",\"email\"],\"version\":1}", json);
        Assert.Equal(credential, StoredCredential.Decode(Encoding.UTF8.GetBytes(json)));
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("{\"version\":2,\"refresh_token\":\"x\"}")]
    [InlineData("{\"version\":1,\"refresh_token\":\"\"}")]
    [InlineData("{\"version\":1}")]
    public void RejectsCorruptOrForeignVersions(string text)
    {
        var error = Assert.Throws<StoreException>(() => StoredCredential.Decode(Encoding.UTF8.GetBytes(text)));
        Assert.Equal(StoreErrorKind.Corrupt, error.Kind);
    }

    [Fact]
    public void ScopesAreOptionalWhenReading() =>
        Assert.Empty(StoredCredential.Decode("{\"version\":1,\"refresh_token\":\"x\"}"u8.ToArray()).Scopes);

    [Fact]
    public void InMemoryStoreNormalizesAccountsAndDeletes()
    {
        var store = new InMemoryTokenStore();
        store.Save("  Ana@Example.TEST ", new StoredCredential("r", []));
        Assert.Equal("r", store.Load("ana@example.test")?.RefreshToken);
        Assert.NotNull(store.RawValue("ANA@example.test"));
        store.Delete("ana@example.test");
        Assert.Null(store.Load("ana@example.test"));
        store.Delete("ana@example.test");
    }

    [Fact]
    public void ToStringHidesTheToken() =>
        Assert.DoesNotContain("super-secret", new StoredCredential("super-secret", []).ToString(), StringComparison.Ordinal);

    [Fact]
    public void AccountKeyIsTrimmedAndLowercased() => Assert.Equal("ana@x.test", AccountKey.Normalize("  Ana@X.Test\n"));
}

public class OAuthClientTests
{
    private const string Desktop = """
        {"installed":{"client_id":"id.example.test","client_secret":"sec","auth_uri":"https://accounts.google.com/o/oauth2/auth",
         "token_uri":"https://oauth2.googleapis.com/token","redirect_uris":["http://localhost"]}}
        """;

    [Fact]
    public void ParsesTheDesktopClientFile()
    {
        var client = OAuthClient.Parse(Encoding.UTF8.GetBytes(Desktop));
        Assert.Equal("id.example.test", client.ClientId);
        Assert.Equal("sec", client.ClientSecret);
        Assert.Equal("https://oauth2.googleapis.com/revoke", client.RevokeUrl.AbsoluteUri);
        Assert.DoesNotContain("sec\"", client.ToString(), StringComparison.Ordinal);
        Assert.Contains("<redacted>", client.ToString(), StringComparison.Ordinal);
        Assert.Equal("OAuthClient(clientID: id.example.test, clientSecret: <redacted>)", client.ToString());
    }

    [Fact]
    public void RejectsWebClientsAndInsecureEndpoints()
    {
        Assert.Throws<AuthException>(() => OAuthClient.Parse("{\"web\":{\"client_id\":\"x\"}}"u8.ToArray()));
        Assert.Throws<AuthException>(() => OAuthClient.Parse("{}"u8.ToArray()));
        Assert.Throws<AuthException>(() => OAuthClient.Parse("not json"u8.ToArray()));
        var insecure = Assert.Throws<AuthException>(
            () => OAuthClient.Parse("{\"installed\":{\"client_id\":\"x\",\"token_uri\":\"http://evil.example.test/token\"}}"u8.ToArray()));
        Assert.Equal(AuthErrorKind.InsecureUrl, insecure.Kind);
        Assert.Equal("token_uri", insecure.Detail);
        var loopback = OAuthClient.Parse("{\"installed\":{\"client_id\":\"x\",\"token_uri\":\"http://127.0.0.1:9/token\"}}"u8.ToArray());
        Assert.Equal("http://127.0.0.1:9/revoke", loopback.RevokeUrl.AbsoluteUri);
    }

    [Fact]
    public void EnvironmentWinsOverFileAndEmbeddedIsLast()
    {
        var missing = Path.Combine(Path.GetTempPath(), "nonexistent-gnative", "oauth-client.json");
        var fromEnvironment = OAuthClient.Load(
            new Dictionary<string, string> { [OAuthClient.IdVariable] = "env-id", [OAuthClient.SecretVariable] = "env-secret" },
            missing);
        Assert.Equal("env-id", fromEnvironment.ClientId);
        Assert.Equal("env-secret", fromEnvironment.ClientSecret);

        var embedded = new OAuthClient("embedded-id");
        Assert.Equal("embedded-id", OAuthClient.Load(new Dictionary<string, string>(), missing, embedded).ClientId);
        var error = Assert.Throws<AuthException>(() => OAuthClient.Load(new Dictionary<string, string>(), missing));
        Assert.Equal(AuthErrorKind.ClientNotConfigured, error.Kind);
    }

    [Fact]
    public void ReadsTheFileAndChecksPermissions()
    {
        var directory = Path.Combine(Path.GetTempPath(), "gn-auth-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "oauth-client.json");
            File.WriteAllText(file, Desktop);
            Assert.Equal("id.example.test", OAuthClient.Load(new Dictionary<string, string>(), file).ClientId);
            if (OperatingSystem.IsWindows())
            {
                // Windows has no mode bits: a file in the profile is private by its ACL, so only existence is checked.
                Assert.True(OAuthClient.HasStrictPermissions(file));
                return;
            }

            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.True(OAuthClient.HasStrictPermissions(file));
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            Assert.False(OAuthClient.HasStrictPermissions(file));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void TheDefaultFileIsUnderTheUserProfile() =>
        Assert.EndsWith(Path.Combine(".config", "gnative", "oauth-client.json"), OAuthClient.DefaultFilePath, StringComparison.Ordinal);

    [Fact]
    public void IdTokenClaimsParse()
    {
        var expiry = DateTimeOffset.FromUnixTimeSeconds(1_900_000_000);
        var claims = IdTokenClaims.Parse(MakeIdToken("a@example.test", expiry));
        Assert.Equal("a@example.test", claims.Email);
        Assert.Equal(expiry, claims.ExpiresAt);
        Assert.Throws<AuthException>(() => IdTokenClaims.Parse("not-a-jwt"));
    }
}
