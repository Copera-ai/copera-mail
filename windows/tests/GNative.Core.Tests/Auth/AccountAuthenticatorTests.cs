using GNative.Core.Auth;
using GNative.Core.Gmail;
using GNative.Core.Tests.Gmail;
using static GNative.Core.Tests.Auth.AuthTestSupport;

namespace GNative.Core.Tests.Auth;

/// <summary>Ports <c>AccountAuthenticatorTests.swift</c>.</summary>
public class AccountAuthenticatorTests
{
    private static InMemoryTokenStore MakeStore(string refresh = "refresh-1")
    {
        var store = new InMemoryTokenStore();
        store.Save(Account, new StoredCredential(refresh, GoogleScope.Standard));
        return store;
    }

    private static AccountAuthenticator Authenticator(StubHandler server, InMemoryTokenStore store, FakeNow? now = null)
    {
        now ??= new FakeNow();
        return new AccountAuthenticator(Account, OAuthTestClient, store, new HttpClient(server), () => now.Date);
    }

    [Fact]
    public async Task RefreshesWithTheStoredTokenAndCaches()
    {
        var server = new StubHandler(_ => StubResponse.Json(TokenJson(access: "a-1")));
        var auth = Authenticator(server, MakeStore());
        Assert.Equal("a-1", await auth.GetAccessTokenAsync(default));
        Assert.Equal("a-1", await auth.GetAccessTokenAsync(default));
        var request = Assert.Single(server.Requests);
        var fields = FormFields(request);
        Assert.Equal("refresh_token", fields["grant_type"]);
        Assert.Equal("refresh-1", fields["refresh_token"]);
        Assert.Equal(OAuthTestClient.ClientId, fields["client_id"]);
        Assert.Equal("client-secret-value", fields["client_secret"]);
        Assert.Equal("application/x-www-form-urlencoded", request.Headers["Content-Type"]);
    }

    [Fact]
    public async Task ConcurrentCallersShareOneRefresh()
    {
        var server = new StubHandler(_ =>
        {
            Thread.Sleep(50);
            return StubResponse.Json(TokenJson(access: "shared"));
        });
        var auth = Authenticator(server, MakeStore());
        var tokens = await Task.WhenAll(Enumerable.Range(0, 25).Select(_ => Task.Run(() => auth.GetAccessTokenAsync(default))));
        Assert.All(tokens, token => Assert.Equal("shared", token));
        Assert.Equal(25, tokens.Length);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task RenewsNearExpiryAndAfterInvalidation()
    {
        var counter = new CallCounter();
        var server = new StubHandler(_ => StubResponse.Json(TokenJson(access: $"a-{counter.Next() + 1}", expiresIn: 3_600)));
        var now = new FakeNow();
        var auth = Authenticator(server, MakeStore(), now);
        Assert.Equal("a-1", await auth.GetAccessTokenAsync(default));
        now.Advance(3_600 - 30);
        Assert.Equal("a-2", await auth.GetAccessTokenAsync(default));
        auth.InvalidateAccessToken();
        Assert.Equal("a-3", await auth.GetAccessTokenAsync(default));
        Assert.Equal(3, server.Requests.Count);
    }

    [Fact]
    public async Task InvalidGrantMeansReauthAndKeepsTheCredential()
    {
        const string body = "{\"error\":\"invalid_grant\",\"error_description\":\"Token has been expired or revoked.\"}";
        var server = new StubHandler(_ => StubResponse.Json(body, 400));
        var store = MakeStore();
        var auth = Authenticator(server, store);
        var error = await Assert.ThrowsAsync<AuthException>(() => auth.GetAccessTokenAsync(default));
        Assert.Equal(AuthErrorKind.ReauthRequired, error.Kind);
        Assert.NotNull(store.Load(Account));
    }

    [Fact]
    public async Task TransientFailuresAreMarkedTransient()
    {
        var offline = new StubHandler(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, "offline"));
        var first = await Assert.ThrowsAsync<AuthException>(() => Authenticator(offline, MakeStore()).GetAccessTokenAsync(default));
        Assert.True(first.IsTransient);

        var unavailable = new StubHandler(_ => StubResponse.Json("{\"error\":\"backend_error\"}", 503));
        var second = await Assert.ThrowsAsync<AuthException>(() => Authenticator(unavailable, MakeStore()).GetAccessTokenAsync(default));
        Assert.True(second.IsTransient);

        var rejected = new StubHandler(_ => StubResponse.Json("{\"error\":\"invalid_client\"}", 401));
        var third = await Assert.ThrowsAsync<AuthException>(() => Authenticator(rejected, MakeStore()).GetAccessTokenAsync(default));
        Assert.False(third.IsTransient);
    }

    [Fact]
    public async Task MissingCredentialFailsWithoutCallingGoogle()
    {
        var server = new StubHandler(_ => StubResponse.Json(TokenJson()));
        var auth = Authenticator(server, new InMemoryTokenStore());
        var error = await Assert.ThrowsAsync<AuthException>(() => auth.GetAccessTokenAsync(default));
        Assert.Equal(AuthErrorKind.NoCredential, error.Kind);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task RotatedRefreshTokenIsPersisted()
    {
        var server = new StubHandler(_ => StubResponse.Json(TokenJson(refresh: "refresh-2")));
        var store = MakeStore();
        await Authenticator(server, store).GetAccessTokenAsync(default);
        Assert.Equal("refresh-2", store.Load(Account)?.RefreshToken);
        Assert.Equal(GoogleScope.Standard, store.Load(Account)?.Scopes);
    }

    [Fact]
    public async Task IdTokenIsServedFromTheRefreshAndRenewedWhenExpired()
    {
        var now = new FakeNow();
        var fresh = MakeIdToken(Account, now.Date.AddSeconds(3_600));
        var server = new StubHandler(_ => StubResponse.Json(TokenJson(idToken: fresh)));
        var auth = Authenticator(server, MakeStore(), now);
        Assert.Equal(fresh, await auth.GetIdTokenAsync(default));
        Assert.Equal(fresh, await auth.GetIdTokenAsync(default));
        Assert.Single(server.Requests);
        now.Advance(7_200);
        await auth.GetIdTokenAsync(default);
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task IdTokenMissingFromResponseIsAnError()
    {
        var server = new StubHandler(_ => StubResponse.Json(TokenJson()));
        var auth = Authenticator(server, MakeStore());
        var error = await Assert.ThrowsAsync<AuthException>(() => auth.GetIdTokenAsync(default));
        Assert.Equal(AuthErrorKind.IdToken, error.Kind);
    }

    [Fact]
    public async Task SignOutRemovesTheStoredCredentialAndRevokes()
    {
        var server = new StubHandler(_ => StubResponse.Json("{}"));
        var store = MakeStore();
        var auth = Authenticator(server, store);
        await auth.SignOutAsync();
        Assert.Null(store.Load(Account));
        var request = Assert.Single(server.Requests);
        Assert.Equal("/revoke", request.Path);
        Assert.Equal("refresh-1", FormFields(request)["token"]);

        var quiet = new StubHandler(_ => StubResponse.Json("{}"));
        var other = MakeStore();
        await Authenticator(quiet, other).SignOutAsync(revoke: false);
        Assert.Null(other.Load(Account));
        Assert.Empty(quiet.Requests);
    }

    [Fact]
    public async Task SignOutStillSucceedsWhenTheRevokeCallFails()
    {
        var server = new StubHandler(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, "offline"));
        var store = MakeStore();
        await Authenticator(server, store).SignOutAsync();
        Assert.Null(store.Load(Account));
    }

    [Fact]
    public async Task ConformsToTheGmailTokenProvider()
    {
        var server = new StubHandler(_ => StubResponse.Json(TokenJson(access: "via-protocol")));
        Assert.Equal("via-protocol", await TokenOf(Authenticator(server, MakeStore())));
    }

    [Fact]
    public async Task EnrollSavesTheCredentialAndPrimesTheCache()
    {
        var server = new StubHandler(_ => StubResponse.Json(TokenJson()));
        var store = new InMemoryTokenStore();
        var now = new FakeNow();
        var result = new SignInResult(Account, "r-new", ["openid"], "primed", now.Date.AddSeconds(3_000), null);
        var auth = AccountAuthenticator.Enroll(result, OAuthTestClient, store, new HttpClient(server), () => now.Date);
        Assert.Equal("primed", await auth.GetAccessTokenAsync(default));
        Assert.Empty(server.Requests);
        Assert.Equal("{\"refresh_token\":\"r-new\",\"scopes\":[\"openid\"],\"version\":1}", System.Text.Encoding.UTF8.GetString(store.RawValue(Account)!));
    }

    [Fact]
    public async Task ACallerThatStopsWaitingDoesNotCancelTheSharedRefresh()
    {
        var release = new ManualResetEventSlim();
        var server = new StubHandler(_ =>
        {
            release.Wait(TimeSpan.FromSeconds(10));
            return StubResponse.Json(TokenJson(access: "late"));
        });
        var auth = Authenticator(server, MakeStore());
        using var cancellation = new CancellationTokenSource();
        var impatient = Task.Run(() => auth.GetAccessTokenAsync(cancellation.Token));
        var patient = Task.Run(() => auth.GetAccessTokenAsync(default));
        await Task.Delay(100);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => impatient);
        release.Set();
        Assert.Equal("late", await patient);
        Assert.Single(server.Requests);
    }

#pragma warning disable CA1859 // The test is about the interface: it must go through IAccessTokenProvider, not the concrete type.
    private static Task<string> TokenOf(IAccessTokenProvider provider) => provider.GetAccessTokenAsync(default);
#pragma warning restore CA1859

    [Fact]
    public void GrantedScopesComeFromTheStore()
    {
        var auth = Authenticator(new StubHandler(_ => new StubResponse()), MakeStore());
        Assert.Equal(GoogleScope.Standard, auth.GrantedScopes());
    }
}
