using System.Globalization;
using GNative.Core.Gmail;

namespace GNative.Core.Sync;

/// <summary>How a failure is told to the UI and what the engine does next.</summary>
internal abstract record SyncFailure
{
    private SyncFailure()
    {
    }

    public bool IsTransient => this is Offline or RateLimited or Transient;

    public string Message => this switch
    {
        Offline => "offline",
        LoginExpired => "login expired",
        RateLimited => "rate limited",
        Transient transient => transient.Text,
        Permanent permanent => permanent.Text,
        _ => "unknown",
    };

    public static SyncFailure From(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (error is SyncException { Kind: SyncErrorKind.TimedOut })
        {
            return new Transient("Timed out. Try again.");
        }

        if (error is not GmailException gmail)
        {
            return new Permanent(error.GetType().Name);
        }

        switch (gmail.Kind)
        {
            case GmailErrorKind.Auth:
                return gmail.IsTransient ? new Offline() : new LoginExpired();
            case GmailErrorKind.Transport:
                return gmail.Transport switch
                {
                    TransportKind.Connect => new Offline(),
                    TransportKind.Timeout => new Transient("Timed out. Try again."),
                    _ => new Transient(ErrorText(gmail)),
                };
            case GmailErrorKind.QuotaTimeout:
                return new Transient("Busy. Try again.");
            case GmailErrorKind.Api:
                if (gmail.Status == 401)
                {
                    return new LoginExpired();
                }

                return gmail.Failure switch
                {
                    Failure.RateLimited => new RateLimited(gmail.RetryAfter),
                    Failure.Ambiguous or Failure.NeverSent => new Transient(ErrorText(gmail)),
                    _ => new Permanent(ErrorText(gmail)),
                };
            default:
                return new Permanent(ErrorText(gmail));
        }
    }

    /// <summary>The error text without anything from the mailbox: operation, status and Google's reason.</summary>
    public static string ErrorText(GmailException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Kind switch
        {
            GmailErrorKind.Api when error.Api is { } api =>
                string.Create(CultureInfo.InvariantCulture, $"{api.Operation}: HTTP {api.Status}{(api.Reason is null ? string.Empty : $" ({api.Reason})")}"),
            GmailErrorKind.Transport => $"{error.Operation}: network error",
            GmailErrorKind.Auth => error.Message,
            GmailErrorKind.HistoryExpired => "history expired",
            GmailErrorKind.QuotaTimeout => "quota wait timed out",
            GmailErrorKind.InvalidArgument => error.Message,
            GmailErrorKind.Decoding => $"{error.Operation}: unexpected answer",
            GmailErrorKind.Batch => error.Message,
            _ => "gmail error",
        };
    }

    /// <summary>An error as the log may carry it: operation, status and reason for Gmail's, the type name otherwise. Never a message that could quote the mailbox.</summary>
    public static string LogText(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error switch
        {
            GmailException gmail => ErrorText(gmail),
            SyncException sync => "sync: " + sync.Kind,
            _ => error.GetType().Name,
        };
    }

    public sealed record Offline : SyncFailure;

    public sealed record LoginExpired : SyncFailure;

    public sealed record RateLimited(double? RetryAfter) : SyncFailure;

    public sealed record Transient(string Text) : SyncFailure;

    public sealed record Permanent(string Text) : SyncFailure;
}

/// <summary>The equivalent of Swift's <c>try?</c>: a failure of a step that must never fail the cycle is dropped. Cancellation still unwinds.</summary>
internal static class BestEffort
{
    public static async Task<T?> TryAsync<T>(Func<Task<T>> step)
    {
        try
        {
            return await step().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // By design: this step is optional, and a failure in it must not fail the caller.
        catch (Exception error) when (error is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return default;
        }
    }

    public static async Task<bool> TryAsync(Func<Task> step)
    {
        try
        {
            await step().ConfigureAwait(false);
            return true;
        }
#pragma warning disable CA1031 // By design: this step is optional, and a failure in it must not fail the caller.
        catch (Exception error) when (error is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return false;
        }
    }
}
