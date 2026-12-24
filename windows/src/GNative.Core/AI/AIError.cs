using System.Globalization;

namespace GNative.Core.AI;

/// <summary>Which case of <see cref="AIError"/> this is. Mirrors the Swift <c>AIError</c> enum (the Keychain case is <see cref="Storage"/>).</summary>
public enum AIErrorKind
{
    /// <summary>401/403: missing, invalid or unauthorized key.</summary>
    Unauthorized,

    /// <summary>429: quota or rate limit; <see cref="AIError.RetryAfter"/> comes from the Retry-After header when present.</summary>
    RateLimited,

    /// <summary>Another HTTP error status (500, 529...).</summary>
    Http,

    /// <summary>Network failure (DNS, connection refused, cut in the middle of the answer).</summary>
    Network,

    /// <summary>Nothing arrived in time.</summary>
    Timeout,

    /// <summary>The answer does not follow the expected protocol.</summary>
    BadResponse,

    /// <summary>Missing configuration (for example the model of a compatible provider).</summary>
    NotConfigured,

    /// <summary>The CLI was not found. With a path, it is the path that was tried (chosen by hand, or that went away).</summary>
    CliNotFound,

    /// <summary>The CLI exists but the system would not run it (permission, invalid format, an unsafe .cmd shim...).</summary>
    CliSpawnFailed,

    /// <summary>The CLI is installed but not signed in.</summary>
    NotSignedIn,

    /// <summary>The CLI ended with an error; no exit code when it was ended by a signal.</summary>
    CliFailed,

    /// <summary>I/O error while launching or talking to the child process.</summary>
    Io,

    /// <summary>The API key store failed (the Windows counterpart of the Swift Keychain error).</summary>
    Storage,

    /// <summary>The model output could not be interpreted (for example the JSON of the suggested replies).</summary>
    BadOutput,
}

/// <summary>
/// Failures of an AI provider. No case carries e-mail text, a key or a provider response body. Compared by value, so tests can
/// assert on <c>AIError.RateLimited(TimeSpan.FromSeconds(7))</c>.
/// </summary>
public sealed record AIError
{
    private AIError(AIErrorKind kind) => Kind = kind;

    public AIErrorKind Kind { get; }

    /// <summary>The HTTP status of <see cref="AIErrorKind.Http"/>.</summary>
    public int? Status { get; private init; }

    public TimeSpan? RetryAfter { get; private init; }

    /// <summary>The CLI name (<c>claude</c> or <c>codex</c>) of the CLI cases.</summary>
    public string? Cli { get; private init; }

    /// <summary>The path of <see cref="AIErrorKind.CliNotFound"/> and <see cref="AIErrorKind.CliSpawnFailed"/>.</summary>
    public string? ProgramPath { get; private init; }

    /// <summary>The reason text of the cases that carry one.</summary>
    public string? Detail { get; private init; }

    public int? ExitCode { get; private init; }

    public static AIError Unauthorized => new(AIErrorKind.Unauthorized);

    public static AIError RateLimited(TimeSpan? retryAfter = null) => new(AIErrorKind.RateLimited) { RetryAfter = retryAfter };

    public static AIError Http(int status) => new(AIErrorKind.Http) { Status = status };

    public static AIError Network => new(AIErrorKind.Network);

    public static AIError Timeout => new(AIErrorKind.Timeout);

    public static AIError BadResponse(string reason) => new(AIErrorKind.BadResponse) { Detail = reason };

    public static AIError NotConfigured(string what) => new(AIErrorKind.NotConfigured) { Detail = what };

    public static AIError CliNotFound(string cli, string? path = null) => new(AIErrorKind.CliNotFound) { Cli = cli, ProgramPath = path };

    public static AIError CliSpawnFailed(string cli, string path, string reason) =>
        new(AIErrorKind.CliSpawnFailed) { Cli = cli, ProgramPath = path, Detail = reason };

    public static AIError NotSignedIn(string cli) => new(AIErrorKind.NotSignedIn) { Cli = cli };

    public static AIError CliFailed(string cli, int? code) => new(AIErrorKind.CliFailed) { Cli = cli, ExitCode = code };

    public static AIError Io(string reason) => new(AIErrorKind.Io) { Detail = reason };

    public static AIError Storage(string reason) => new(AIErrorKind.Storage) { Detail = reason };

    public static AIError BadOutput => new(AIErrorKind.BadOutput);

    /// <summary>The <see cref="AIError"/> of any exception a stream failed with (providers only fail with <see cref="AIException"/>; anything else is a network failure).</summary>
    public static AIError From(Exception error) => error is AIException ai ? ai.Error : Network;

    public string Description => Kind switch
    {
        AIErrorKind.Unauthorized => "the provider rejected the credentials",
        AIErrorKind.RateLimited => "rate limited by the provider",
        AIErrorKind.Http => string.Create(CultureInfo.InvariantCulture, $"the provider answered with HTTP {Status}"),
        AIErrorKind.Network => "network error",
        AIErrorKind.Timeout => "timed out waiting for the provider",
        AIErrorKind.BadResponse => $"unexpected response from the provider: {Detail}",
        AIErrorKind.NotConfigured => $"provider not configured: {Detail}",
        AIErrorKind.CliNotFound => ProgramPath is { } tried
            ? $"the {Cli} CLI was not found at {tried}"
            : $"the {Cli} CLI was not found (searched PATH and the usual folders)",
        AIErrorKind.CliSpawnFailed => $"the {Cli} CLI at {ProgramPath} could not be started: {Detail}",
        AIErrorKind.NotSignedIn => $"the {Cli} CLI is not signed in",
        AIErrorKind.CliFailed => string.Create(CultureInfo.InvariantCulture, $"the {Cli} CLI failed (exit code {(ExitCode is { } code ? code.ToString(CultureInfo.InvariantCulture) : "none")})"),
        AIErrorKind.Io => $"I/O error: {Detail}",
        AIErrorKind.Storage => $"key store error: {Detail}",
        AIErrorKind.BadOutput => "could not parse the model output",
        _ => "unknown AI error",
    };

    public override string ToString() => Description;
}

/// <summary>The exception every provider fails with. <see cref="Error"/> says what happened.</summary>
public sealed class AIException : Exception
{
    public AIException(AIError error)
        : base(Describe(error))
    {
        Error = error;
    }

    public AIError Error { get; }

    private static string Describe(AIError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Description;
    }
}
