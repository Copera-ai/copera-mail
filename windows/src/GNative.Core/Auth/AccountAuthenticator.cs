using GNative.Core.Gmail;

namespace GNative.Core.Auth;

/// <summary>
/// Tokens of <b>one</b> account. The access token lives only in memory; the refresh token lives in the <see cref="ITokenStore"/>.
/// Only one refresh runs at a time: concurrent callers share it.
/// </summary>
public sealed class AccountAuthenticator : IAccessTokenProvider
{
    /// <summary>Renew this long before the expiry.</summary>
    internal static readonly TimeSpan ExpirySkew = TimeSpan.FromSeconds(60);

    private readonly TokenClient _tokenClient;
    private readonly ITokenStore _store;
    private readonly Func<DateTimeOffset> _now;
    private readonly Lock _gate = new();
    private string? _accessToken;
    private DateTimeOffset _accessExpiry = DateTimeOffset.MinValue;
    private string? _idToken;
    private Task<string>? _inflight;
    private CancellationTokenSource? _inflightSource;

    public AccountAuthenticator(string account, OAuthClient client, ITokenStore store, HttpClient http, Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(http);
        Account = AccountKey.Normalize(account);
        _tokenClient = new TokenClient(client, http);
        _store = store;
        _now = now ?? (static () => DateTimeOffset.UtcNow);
    }

    public string Account { get; }

    /// <summary>Persists a fresh sign-in (refresh token in the store) and returns the authenticator primed with its access token.</summary>
    public static AccountAuthenticator Enroll(
        SignInResult result,
        OAuthClient client,
        ITokenStore store,
        HttpClient http,
        Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(store);
        try
        {
            store.Save(result.Email, new StoredCredential(result.RefreshToken, result.Scopes));
        }
        catch (StoreException error)
        {
            throw AuthException.FromStore(error);
        }

        var authenticator = new AccountAuthenticator(result.Email, client, store, http, now);
        authenticator.Prime(result.AccessToken, result.AccessTokenExpiry, result.IdToken);
        return authenticator;
    }

    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (HasValidAccessToken() && _accessToken is { } token)
            {
                return token;
            }
        }

        return await RefreshSharedAsync(cancellationToken).ConfigureAwait(false);
    }

    public void InvalidateAccessToken()
    {
        lock (_gate)
        {
            _accessToken = null;
            _accessExpiry = DateTimeOffset.MinValue;
        }
    }

    /// <summary>The ID token for the push relay's <c>Bearer</c>; renews when missing or about to expire.</summary>
    public async Task<string> GetIdTokenAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_idToken is { } token && ExpiryOf(token) is { } expiry && expiry - _now() > ExpirySkew)
            {
                return token;
            }
        }

        await RefreshSharedAsync(cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            return _idToken ?? throw AuthException.IdTokenProblem("the token response had no id_token");
        }
    }

    public IReadOnlyList<string> GrantedScopes()
    {
        try
        {
            return _store.Load(Account)?.Scopes ?? [];
        }
        catch (StoreException error)
        {
            throw AuthException.FromStore(error);
        }
    }

    /// <summary>Removes the account's credential from the store; with <paramref name="revoke"/> the refresh token is also revoked at Google (best effort).</summary>
    public async Task SignOutAsync(bool revoke = true, CancellationToken cancellationToken = default)
    {
        StoredCredential? credential = null;
        try
        {
            credential = _store.Load(Account);
        }
        catch (StoreException)
        {
            // An unreadable credential cannot be revoked, but it is still deleted below.
        }

        InvalidateAccessToken();
        CancellationTokenSource? running;
        lock (_gate)
        {
            _idToken = null;
            running = _inflightSource;
            _inflight = null;
            _inflightSource = null;
        }

        if (running is not null)
        {
            await running.CancelAsync().ConfigureAwait(false);
        }

        try
        {
            _store.Delete(Account);
        }
        catch (StoreException error)
        {
            throw AuthException.FromStore(error);
        }

        if (revoke && credential is not null)
        {
            await _tokenClient.RevokeAsync(credential.RefreshToken, cancellationToken).ConfigureAwait(false);
        }
    }

    private static DateTimeOffset? ExpiryOf(string idToken)
    {
        try
        {
            return IdTokenClaims.Parse(idToken).ExpiresAt;
        }
        catch (AuthException)
        {
            return null;
        }
    }

    private void Prime(string accessToken, DateTimeOffset expiry, string? idToken)
    {
        lock (_gate)
        {
            _accessToken = accessToken;
            _accessExpiry = expiry;
            _idToken = idToken;
        }
    }

    private bool HasValidAccessToken() => _accessToken is not null && _accessExpiry - _now() > ExpirySkew;

    // MARK: Single flight

    private async Task<string> RefreshSharedAsync(CancellationToken cancellationToken)
    {
        Task<string> task;
        lock (_gate)
        {
            if (_inflight is null)
            {
                // The refresh belongs to every waiting caller, not to the first one: only sign-out cancels it.
                var source = new CancellationTokenSource();
                _inflightSource = source;
                var started = Task.Run(() => PerformRefreshAsync(source.Token), CancellationToken.None);
                _inflight = started;
                _ = started.ContinueWith(
                    _ => Finish(started, source),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            task = _inflight;
        }

        return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private void Finish(Task<string> task, CancellationTokenSource source)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_inflight, task))
            {
                _inflight = null;
                _inflightSource = null;
            }
        }

        source.Dispose();
    }

    private async Task<string> PerformRefreshAsync(CancellationToken cancellationToken)
    {
        StoredCredential credential;
        try
        {
            credential = _store.Load(Account) ?? throw AuthException.NoCredential();
        }
        catch (StoreException error)
        {
            throw AuthException.FromStore(error);
        }

        var response = await _tokenClient.RefreshAsync(credential.RefreshToken, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            _accessToken = response.AccessToken;
            _accessExpiry = _now().AddSeconds(response.ExpiresIn);
            if (response.IdToken is { } id)
            {
                _idToken = id;
            }
        }

        if (response.RefreshToken is { } rotated && rotated != credential.RefreshToken)
        {
            try
            {
                _store.Save(Account, new StoredCredential(rotated, response.Scopes ?? credential.Scopes));
            }
            catch (StoreException)
            {
                // The access token is good for this session; the old refresh token still works until Google retires it.
            }
        }

        return response.AccessToken;
    }
}
