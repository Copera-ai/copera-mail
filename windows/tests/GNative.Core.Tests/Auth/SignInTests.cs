using GNative.Core.Auth;
using GNative.Core.Tests.Gmail;
using static GNative.Core.Tests.Auth.AuthTestSupport;

namespace GNative.Core.Tests.Auth;

/// <summary>Ports the <c>Loopback server</c> suite of <c>SignInTests.swift</c>.</summary>
public class LoopbackServerTests
{
    [Fact]
    public async Task ReceivesTheRedirectOnLoopback()
    {
        using var server = LoopbackServer.Start();
        Assert.True(server.Port > 0);
        Assert.Equal($"http://127.0.0.1:{server.Port}/", server.RedirectUri);
        var status = Fetch(server.RedirectUri + "?code=abc%2F1&state=xyz");
        var callback = await server.WaitForCallbackAsync(default);
        Assert.Equal(new OAuthCallback("abc/1", "xyz", null), callback);
        Assert.Equal(200, await status);
    }

    [Fact]
    public async Task IgnoresFaviconAndKeepsWaiting()
    {
        using var server = LoopbackServer.Start();
        Assert.Equal(404, await Fetch($"http://127.0.0.1:{server.Port}/favicon.ico"));
        var status = Fetch(server.RedirectUri + "?error=access_denied&state=s");
        var callback = await server.WaitForCallbackAsync(default);
        Assert.Equal("access_denied", callback.Error);
        Assert.Equal(400, await status);
    }

    [Fact]
    public async Task CancellingTheWaitClosesTheServer()
    {
        using var server = LoopbackServer.Start();
        using var cancellation = new CancellationTokenSource();
        var waiting = server.WaitForCallbackAsync(cancellation.Token);
        await Task.Delay(50);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        await Task.Delay(100);
        Assert.Null(await Fetch($"http://127.0.0.1:{server.Port}/?code=late&state=s"));
    }

    [Fact]
    public async Task FailEndsTheWaitWithThatError()
    {
        using var server = LoopbackServer.Start();
        var waiting = server.WaitForCallbackAsync(default);
        await Task.Delay(50);
        server.Fail(AuthException.TimedOut());
        var error = await Assert.ThrowsAsync<AuthException>(() => waiting);
        Assert.Equal(AuthErrorKind.TimedOut, error.Kind);
    }

    [Fact]
    public async Task StoppingTheServerEndsTheWaitWithCancellationAndReleasesThePort()
    {
        using var server = LoopbackServer.Start();
        var port = server.Port;
        var waiting = server.WaitForCallbackAsync(default);
        await Task.Delay(50);
        server.Stop();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        await Task.Delay(100);
        Assert.Null(await Fetch($"http://127.0.0.1:{port}/?code=late"));
    }

    [Fact]
    public void ParsesOnlyTheRootCallback()
    {
        Assert.Equal(new OAuthCallback("1", "2", null), LoopbackServer.ParseRequest("GET /?code=1&state=2 HTTP/1.1\r\nHost: x\r\n\r\n").Callback);
        Assert.Null(LoopbackServer.ParseRequest("GET /other?code=1 HTTP/1.1\r\n\r\n").Callback);
        Assert.Null(LoopbackServer.ParseRequest("POST /?code=1 HTTP/1.1\r\n\r\n").Callback);
        Assert.Null(LoopbackServer.ParseRequest("GET / HTTP/1.1\r\n\r\n").Callback);
        Assert.Null(LoopbackServer.ParseRequest(string.Empty).Callback);
    }

    [Fact]
    public void ItBindsToTheLoopbackAddressOnly()
    {
        using var server = LoopbackServer.Start();
        Assert.StartsWith("http://127.0.0.1:", server.RedirectUri, StringComparison.Ordinal);
    }
}

/// <summary>Ports the <c>Google sign-in</c> suite of <c>SignInTests.swift</c>.</summary>
public class SignInTests
{
    private static GoogleSignIn MakeSignIn(StubHandler server, TimeSpan? timeout = null) =>
        new(OAuthTestClient, new HttpClient(server), timeout ?? TimeSpan.FromSeconds(30), () => DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));

    [Fact]
    public async Task FullFlowExchangesTheCodeWithTheVerifier()
    {
        var idToken = MakeIdToken("Ana@Example.test", DateTimeOffset.FromUnixTimeSeconds(1_900_000_000));
        var server = new StubHandler(_ => StubResponse.Json(
            TokenJson(access: "acc", refresh: "ref", idToken: idToken, scope: "openid email https://www.googleapis.com/auth/gmail.modify")));
        Uri? captured = null;
        var result = await MakeSignIn(server).SignInAsync(
            async url =>
            {
                captured = url;
                var query = Query(url);
                await Fetch(query["redirect_uri"] + "?code=auth-code&state=" + query["state"]);
            },
            loginHint: "ana@example.test");
        Assert.Equal("ana@example.test", result.Email);
        Assert.Equal("ref", result.RefreshToken);
        Assert.Equal("acc", result.AccessToken);
        Assert.Equal(["openid", "email", "https://www.googleapis.com/auth/gmail.modify"], result.Scopes);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_800_003_600), result.AccessTokenExpiry);
        Assert.DoesNotContain("ref", result.ToString(), StringComparison.Ordinal);

        var parameters = Query(captured!);
        Assert.Equal("code", parameters["response_type"]);
        Assert.Equal("S256", parameters["code_challenge_method"]);
        Assert.Equal("offline", parameters["access_type"]);
        Assert.Equal("ana@example.test", parameters["login_hint"]);
        Assert.Equal(string.Join(' ', GoogleScope.Standard), parameters["scope"]);
        Assert.StartsWith("http://127.0.0.1:", parameters["redirect_uri"], StringComparison.Ordinal);
        var challenge = parameters["code_challenge"];

        var exchange = FormFields(server.Requests[0]);
        Assert.Equal("authorization_code", exchange["grant_type"]);
        Assert.Equal("auth-code", exchange["code"]);
        Assert.Equal(parameters["redirect_uri"], exchange["redirect_uri"]);
        Assert.Equal(challenge, Pkce.ChallengeFor(exchange["code_verifier"]));
    }

    [Fact]
    public async Task StateMismatchIsRejectedBeforeTheExchange()
    {
        var server = new StubHandler(_ => StubResponse.Json(TokenJson()));
        var error = await Assert.ThrowsAsync<AuthException>(() => MakeSignIn(server).SignInAsync(async url =>
            await Fetch(Query(url)["redirect_uri"] + "?code=c&state=forged")));
        Assert.Equal(AuthErrorKind.StateMismatch, error.Kind);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task UserDenialSurfacesAsAccessDenied()
    {
        var server = new StubHandler(_ => StubResponse.Json(TokenJson()));
        var error = await Assert.ThrowsAsync<AuthException>(() => MakeSignIn(server).SignInAsync(async url =>
            await Fetch(Query(url)["redirect_uri"] + "?error=access_denied")));
        Assert.Equal(AuthErrorKind.AccessDenied, error.Kind);
        Assert.Equal("access_denied", error.Detail);
    }

    [Fact]
    public async Task MissingRefreshTokenIsAnError()
    {
        var idToken = MakeIdToken("a@example.test", DateTimeOffset.FromUnixTimeSeconds(1_900_000_000));
        var server = new StubHandler(_ => StubResponse.Json(TokenJson(idToken: idToken)));
        var error = await Assert.ThrowsAsync<AuthException>(() => MakeSignIn(server).SignInAsync(async url =>
        {
            var query = Query(url);
            await Fetch(query["redirect_uri"] + "?code=c&state=" + query["state"]);
        }));
        Assert.Equal(AuthErrorKind.MissingRefreshToken, error.Kind);
    }

    [Fact]
    public async Task CancellingTheTokenStopsTheFlow()
    {
        var server = new StubHandler(_ => StubResponse.Json(TokenJson()));
        var signIn = MakeSignIn(server);
        Uri? opened = null;
        using var cancellation = new CancellationTokenSource();
        var task = signIn.SignInAsync(
            url =>
            {
                opened = url;
                return Task.CompletedTask;
            },
            cancellationToken: cancellation.Token);
        await Task.Delay(200);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        var redirect = Query(opened!)["redirect_uri"];
        await Task.Delay(100);
        Assert.Null(await Fetch(redirect + "?code=late"));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task TimesOutWhenTheUserNeverReturns()
    {
        var server = new StubHandler(_ => StubResponse.Json(TokenJson()));
        var error = await Assert.ThrowsAsync<AuthException>(() =>
            MakeSignIn(server, TimeSpan.FromMilliseconds(100)).SignInAsync(_ => Task.CompletedTask));
        Assert.Equal(AuthErrorKind.TimedOut, error.Kind);
    }

    [Fact]
    public async Task AnIdTokenWithoutAnEmailIsAnError()
    {
        var token = Pkce.Base64UrlEncode("{\"alg\":\"none\"}"u8) + "." + Pkce.Base64UrlEncode("{\"sub\":\"s\"}"u8) + ".sig";
        var server = new StubHandler(_ => StubResponse.Json(TokenJson(refresh: "r", idToken: token)));
        var error = await Assert.ThrowsAsync<AuthException>(() => MakeSignIn(server).SignInAsync(async url =>
        {
            var query = Query(url);
            await Fetch(query["redirect_uri"] + "?code=c&state=" + query["state"]);
        }));
        Assert.Equal(AuthErrorKind.IdToken, error.Kind);
    }
}
