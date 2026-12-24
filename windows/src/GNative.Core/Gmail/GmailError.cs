using System.Text.Json;

namespace GNative.Core.Gmail;

/// <summary>An error answer from Google (HTTP status plus the decoded error body).</summary>
public sealed record ApiError(string Operation, int Status, string? Reason, string Message, double? RetryAfter = null)
{
    /// <summary>Lower case without punctuation, so <c>rateLimitExceeded</c>, <c>RATE_LIMIT_EXCEEDED</c> and <c>rate-limit-exceeded</c> match.</summary>
    internal static string Normalized(string reason) => new(reason.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    public Failure Failure
    {
        get
        {
            var key = Reason is null ? null : Normalized(Reason);
            var isRateReason = key is "ratelimitexceeded" or "userratelimitexceeded";
            return Status switch
            {
                429 => key is "dailylimitexceeded" or "quotaexceeded" ? Failure.Permanent : Failure.RateLimited,
                403 => isRateReason ? Failure.RateLimited : Failure.Permanent,
                408 or (>= 500 and <= 599) => Failure.Ambiguous,
                _ => Failure.Permanent,
            };
        }
    }
}

/// <summary>What a failed call says about whether the server may have acted on it.</summary>
public enum Failure
{
    /// <summary>The request provably never reached the server's logic (could not connect, token refresh failed offline).</summary>
    NeverSent,

    /// <summary>Rejected for rate before processing (429, 403 rate reasons).</summary>
    RateLimited,

    /// <summary>5xx or timeout: the server may or may not have done the work.</summary>
    Ambiguous,

    /// <summary>Retrying gives the same answer.</summary>
    Permanent,
}

public enum TransportKind
{
    /// <summary>Could not connect (offline, DNS, refused): nothing was sent.</summary>
    Connect,
    Timeout,
    Other,
}

public enum GmailErrorKind
{
    Api,
    Transport,
    Auth,

    /// <summary><c>history.list</c> answered 404: <c>startHistoryId</c> is too old and the mailbox must be resynced.</summary>
    HistoryExpired,
    InvalidArgument,
    Decoding,
    Batch,

    /// <summary>The quota governor could not make room for the call within <see cref="QuotaGovernor.MaxWait"/>: nothing was sent.</summary>
    QuotaTimeout,
}

/// <summary>Every failure of the Gmail client. Mirrors the Swift <c>GmailError</c> enum: <see cref="Kind"/> says which case it is.</summary>
public sealed class GmailException : Exception
{
    private GmailException(
        GmailErrorKind kind,
        string message,
        ApiError? api = null,
        string operation = "",
        TransportKind transport = TransportKind.Other,
        bool transient = false)
        : base(message)
    {
        Kind = kind;
        Api = api;
        Operation = operation;
        Transport = transport;
        IsTransient = transient;
    }

    public GmailErrorKind Kind { get; }

    /// <summary>The decoded Google answer, for <see cref="GmailErrorKind.Api"/>.</summary>
    public ApiError? Api { get; }

    public string Operation { get; }

    public TransportKind Transport { get; }

    /// <summary>For <see cref="GmailErrorKind.Auth"/>: whether the token provider said trying again later may help.</summary>
    public bool IsTransient { get; }

    public static GmailException FromApi(ApiError error) => new(GmailErrorKind.Api, $"{error.Operation} failed: HTTP {error.Status}", api: error);

    public static GmailException FromTransport(string operation, TransportKind kind, string message) =>
        new(GmailErrorKind.Transport, $"{operation} transport failure ({kind}): {message}", operation: operation, transport: kind);

    public static GmailException FromAuth(string message, bool transient) => new(GmailErrorKind.Auth, message, transient: transient);

    public static GmailException HistoryExpired() => new(GmailErrorKind.HistoryExpired, "history id too old: resync the mailbox");

    public static GmailException InvalidArgument(string message) => new(GmailErrorKind.InvalidArgument, message);

    public static GmailException Decoding(string operation, string message) =>
        new(GmailErrorKind.Decoding, $"{operation} answered something unreadable: {message}", operation: operation);

    public static GmailException BatchFailure(string message) => new(GmailErrorKind.Batch, message);

    public static GmailException QuotaTimeout() => new(GmailErrorKind.QuotaTimeout, "the quota wait exceeded its deadline");

    public Failure Failure => Kind switch
    {
        GmailErrorKind.Api => Api!.Failure,
        GmailErrorKind.Transport => Transport == TransportKind.Connect ? Failure.NeverSent : Failure.Ambiguous,
        GmailErrorKind.Auth => IsTransient ? Failure.NeverSent : Failure.Permanent,
        _ => Failure.Permanent,
    };

    public int? Status => Api?.Status;

    public double? RetryAfter => Api?.RetryAfter;

    /// <summary>Builds the error for a non-2xx answer; the body is Google's <c>{"error":{...}}</c> envelope when it can be read.</summary>
    internal static GmailException Parse(string operation, int status, ReadOnlySpan<byte> data, string? retryAfter)
    {
        string? reason = null;
        string? message = null;
        try
        {
            using var document = JsonDocument.Parse(data.ToArray());
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object)
            {
                message = Text(error, "message");
                reason = Text(error, "status");
                if (error.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
                {
                    reason = Text(errors[0], "reason") ?? reason;
                }
            }
        }
        catch (JsonException)
        {
            // An unreadable body keeps the status only, as in the Swift client.
        }

        return FromApi(new ApiError(operation, status, reason, message ?? $"HTTP {status}", UrlEncoding.Seconds(retryAfter)));

        static string? Text(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }
}

/// <summary>How much a call tolerates being repeated.</summary>
public enum RetryClass
{
    /// <summary>Reads and idempotent writes: retry everything that is not permanent.</summary>
    Idempotent,

    /// <summary>Creates: retry only what was refused before processing, or never sent.</summary>
    Create,

    /// <summary>Sends mail: retry only what provably never left.</summary>
    Send,
}

public static class RetryClassExtensions
{
    public static bool Allows(this RetryClass retryClass, GmailException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var failure = error.Failure;
        return retryClass switch
        {
            RetryClass.Idempotent => failure != Failure.Permanent,
            RetryClass.Create => failure is Failure.NeverSent or Failure.RateLimited,
            _ => failure == Failure.NeverSent,
        };
    }
}
