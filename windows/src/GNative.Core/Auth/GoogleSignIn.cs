using System.Text;

namespace GNative.Core.Auth;

/// <summary>The outcome of a completed sign-in. Contains secrets: never log it. <see cref="ToString"/> redacts them.</summary>
public sealed record SignInResult(
    string Email,
    string RefreshToken,
    IReadOnlyList<string> Scopes,
    string AccessToken,
    DateTimeOffset AccessTokenExpiry,
    string? IdToken)
{
    public override string ToString() => $"SignInResult(email: {Email}, tokens: <redacted>)";
}

/// <summary>Authorization-code flow with PKCE and a loopback redirect.</summary>
public sealed class GoogleSignIn
{
    /// <summary>How long to wait for the user in the browser, by default.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

    private readonly OAuthClient _client;
    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;
    private readonly Func<DateTimeOffset> _now;

    public GoogleSignIn(OAuthClient client, HttpClient http, TimeSpan? timeout = null, Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(http);
        _client = client;
        _http = http;
        _timeout = timeout ?? DefaultTimeout;
        _now = now ?? (static () => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Opens <paramref name="openBrowser"/> with the consent URL and waits for the redirect. Cancelling the token cancels the flow
    /// (the loopback port closes and <see cref="OperationCanceledException"/> is thrown; a cancel is never an <see cref="AuthException"/>).
    /// </summary>
    public async Task<SignInResult> SignInAsync(
        Func<Uri, Task> openBrowser,
        IReadOnlyList<string>? scopes = null,
        string? loginHint = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(openBrowser);
        using var server = LoopbackServer.Start();
        try
        {
            return await RunAsync(server, scopes ?? GoogleScope.Standard, loginHint, openBrowser, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthException error) when (error.Kind == AuthErrorKind.Cancelled)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    internal Uri AuthorizationUrl(IReadOnlyList<string> scopes, Pkce pkce, string state, string redirect, string? loginHint)
    {
        List<KeyValuePair<string, string>> items =
        [
            new("client_id", _client.ClientId),
            new("redirect_uri", redirect),
            new("response_type", "code"),
            new("scope", string.Join(' ', scopes)),
            new("code_challenge", pkce.Challenge),
            new("code_challenge_method", "S256"),
            new("state", state),
            new("access_type", "offline"),
            new("prompt", "consent"),
        ];
        if (loginHint is not null)
        {
            items.Add(new("login_hint", loginHint));
        }

        var query = new StringBuilder();
        foreach (var (name, value) in items)
        {
            query.Append(query.Length == 0 ? string.Empty : "&").Append(Uri.EscapeDataString(name)).Append('=').Append(Uri.EscapeDataString(value));
        }

        var builder = new UriBuilder(_client.AuthUrl) { Query = query.ToString() };
        return builder.Uri;
    }

    private async Task<SignInResult> RunAsync(
        LoopbackServer server,
        IReadOnlyList<string> scopes,
        string? loginHint,
        Func<Uri, Task> openBrowser,
        CancellationToken cancellationToken)
    {
        var pkce = Pkce.Generate();
        var state = Pkce.RandomToken(24);
        var redirect = server.RedirectUri;
        var url = AuthorizationUrl(scopes, pkce, state, redirect, loginHint);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _ = Task.Delay(_timeout, timer.Token).ContinueWith(
            _ => server.Fail(AuthException.TimedOut()),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnRanToCompletion,
            TaskScheduler.Default);
        try
        {
            await openBrowser(url).ConfigureAwait(false);
            var callback = await server.WaitForCallbackAsync(cancellationToken).ConfigureAwait(false);
            if (callback.Error is { } denied)
            {
                throw AuthException.AccessDenied(denied);
            }

            if (callback.State != state)
            {
                throw AuthException.StateMismatch();
            }

            var code = callback.Code ?? throw AuthException.InvalidResponse("redirect without code");
            var tokens = await new TokenClient(_client, _http).ExchangeAsync(code, pkce.Verifier, redirect, cancellationToken).ConfigureAwait(false);
            var refresh = tokens.RefreshToken ?? throw AuthException.MissingRefreshToken();
            var email = tokens.IdToken is { } idToken ? IdTokenClaims.Parse(idToken).Email : null;
            if (string.IsNullOrEmpty(email))
            {
                throw AuthException.IdTokenProblem("no e-mail in the ID token");
            }

            return new SignInResult(
                AccountKey.Normalize(email),
                refresh,
                tokens.Scopes ?? scopes,
                tokens.AccessToken,
                _now().AddSeconds(tokens.ExpiresIn),
                tokens.IdToken);
        }
        finally
        {
            await timer.CancelAsync().ConfigureAwait(false);
        }
    }
}
