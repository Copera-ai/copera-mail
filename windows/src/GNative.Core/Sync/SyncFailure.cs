using GNative.Core.Imap;
using GNative.Core.Smtp;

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
        switch (error)
        {
            case ImapException imap:
                return Classify(imap);
            case SmtpException smtp:
                return Classify(smtp);
            case SyncException { Kind: SyncErrorKind.TimedOut }:
                return new Transient("Timed out. Try again.");
            case SyncException sync:
                return new Permanent("sync: " + sync.Kind);
            default:
                return new Permanent(error.GetType().Name);
        }
    }

    private static SyncFailure Classify(ImapException error)
    {
        switch (error.Kind)
        {
            case ImapErrorKind.AuthenticationFailed:
                return new LoginExpired();
            case ImapErrorKind.Connection:
                return new Offline();
            case ImapErrorKind.Timeout:
                return new Transient("Timed out. Try again.");
            case ImapErrorKind.ProtocolViolation:
                return new Transient("Unexpected answer from the server.");
            default:
                var text = error.ServerText.ToLowerInvariant();
                if (error.Code == ImapFailureCode.Unavailable || text.Contains("too many", StringComparison.Ordinal) || text.Contains("throttl", StringComparison.Ordinal))
                {
                    return new RateLimited();
                }

                if (error.Code is ImapFailureCode.AuthenticationFailed or ImapFailureCode.AuthorizationFailed)
                {
                    return new LoginExpired();
                }

                return new Permanent("The server refused a command.");
        }
    }

    private static SyncFailure Classify(SmtpException error) => error.Kind switch
    {
        SmtpErrorKind.AuthenticationFailed or SmtpErrorKind.AuthenticationUnsupported => new LoginExpired(),
        SmtpErrorKind.Connection => new Offline(),
        SmtpErrorKind.Timeout => new Transient("Timed out. Try again."),
        SmtpErrorKind.TransientFailure => new Transient("The mail server asked to try again later."),
        SmtpErrorKind.MessageTooLarge => new Permanent("The message is too large."),
        SmtpErrorKind.RejectedRecipient => new Permanent("A recipient was refused."),
        _ => new Permanent("The message was refused."),
    };

    /// <summary>An error as the log may carry it: the type and, for the typed ones, the kind. Never a message that could quote the mailbox.</summary>
    public static string LogText(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error switch
        {
            ImapException imap => "imap: " + imap.Kind,
            SmtpException smtp => "smtp: " + smtp.Kind,
            SyncException sync => "sync: " + sync.Kind,
            _ => error.GetType().Name,
        };
    }

    public sealed record Offline : SyncFailure;

    public sealed record LoginExpired : SyncFailure;

    public sealed record RateLimited : SyncFailure;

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
