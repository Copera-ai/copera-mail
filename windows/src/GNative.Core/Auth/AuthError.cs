namespace GNative.Core.Auth;

public enum StoreErrorKind
{
    /// <summary>The stored value is not valid JSON, has another version or an empty token.</summary>
    Corrupt,

    /// <summary>The platform store failed (file system, DPAPI).</summary>
    Storage,
}

public sealed class StoreException : Exception
{
    public StoreException(StoreErrorKind kind, string message, Exception? inner = null)
        : base(message, inner) => Kind = kind;

    public StoreErrorKind Kind { get; }

    public static StoreException Corrupt() => new(StoreErrorKind.Corrupt, "the stored credential is corrupt");
}

public enum AuthErrorKind
{
    ClientNotConfigured,
    ClientInvalid,
    InsecureUrl,
    StateMismatch,

    /// <summary>The user refused, or Google returned an <c>error</c> on the redirect.</summary>
    AccessDenied,
    Cancelled,
    TimedOut,
    Loopback,

    /// <summary><c>invalid_grant</c>: the refresh token was revoked or expired; the user must sign in again.</summary>
    ReauthRequired,
    TokenEndpoint,
    Network,
    InvalidResponse,
    MissingRefreshToken,
    NoCredential,
    Store,
    IdToken,
}

/// <summary>Every failure of the sign-in and token code. Mirrors the Swift <c>AuthError</c> enum: <see cref="Kind"/> says which case it is.</summary>
public sealed class AuthException : Exception, Gmail.ITransientFailure
{
    private AuthException(AuthErrorKind kind, string detail, int status = 0, string? code = null, string? description = null, Exception? inner = null)
        : base(detail.Length == 0 ? kind.ToString() : kind + ": " + detail, inner)
    {
        Kind = kind;
        Detail = detail;
        Status = status;
        Code = code;
        Description = description;
    }

    public AuthErrorKind Kind { get; }

    /// <summary>The short text of the case (a variable name, a field, the redirect's <c>error</c>); never a token.</summary>
    public string Detail { get; }

    public int Status { get; }

    public string? Code { get; }

    public string? Description { get; }

    /// <summary>Trying again later may work (network, 5xx).</summary>
    public bool IsTransient => Kind == AuthErrorKind.Network || (Kind == AuthErrorKind.TokenEndpoint && Status >= 500);

    public static AuthException ClientNotConfigured(string detail) => new(AuthErrorKind.ClientNotConfigured, detail);

    public static AuthException ClientInvalid(string detail) => new(AuthErrorKind.ClientInvalid, detail);

    public static AuthException InsecureUrl(string name) => new(AuthErrorKind.InsecureUrl, name);

    public static AuthException StateMismatch() => new(AuthErrorKind.StateMismatch, string.Empty);

    public static AuthException AccessDenied(string error) => new(AuthErrorKind.AccessDenied, error);

    public static AuthException Cancelled() => new(AuthErrorKind.Cancelled, string.Empty);

    public static AuthException TimedOut() => new(AuthErrorKind.TimedOut, string.Empty);

    public static AuthException Loopback(string detail) => new(AuthErrorKind.Loopback, detail);

    public static AuthException ReauthRequired() => new(AuthErrorKind.ReauthRequired, string.Empty);

    public static AuthException TokenEndpoint(int status, string? code, string? description) =>
        new(AuthErrorKind.TokenEndpoint, FormattableString.Invariant($"HTTP {status} {code}"), status, code, description);

    public static AuthException Network(string detail) => new(AuthErrorKind.Network, detail);

    public static AuthException InvalidResponse(string detail) => new(AuthErrorKind.InvalidResponse, detail);

    public static AuthException MissingRefreshToken() => new(AuthErrorKind.MissingRefreshToken, string.Empty);

    public static AuthException NoCredential() => new(AuthErrorKind.NoCredential, string.Empty);

    public static AuthException FromStore(StoreException error) => new(AuthErrorKind.Store, error.Kind.ToString(), inner: error);

    public static AuthException IdTokenProblem(string detail) => new(AuthErrorKind.IdToken, detail);
}
