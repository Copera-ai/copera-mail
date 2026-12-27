using GNative.Core.Imap;
using GNative.Core.Model;
using GNative.Core.Smtp;

namespace GNative.Core.Accounts;

/// <summary>Why connecting an account with an app password failed, in the terms the onboarding explains to the user.</summary>
public enum AccountConnectorError
{
    /// <summary>Google refused the login: most likely the password is not an app password, or it was revoked.</summary>
    WrongPassword,

    /// <summary>IMAP is turned off for the account or blocked by the Workspace admin.</summary>
    ImapDisabled,

    /// <summary>Could not reach Google in time.</summary>
    Network,

    /// <summary>The login worked but the app could not store the account yet (the sync engine is not connected).</summary>
    NotReady,

    /// <summary>Anything else the server said.</summary>
    Other,
}

/// <summary>A failed connection attempt. The message names only the kind; the server's words are never kept.</summary>
public sealed class AccountConnectorException : Exception
{
    public AccountConnectorException(AccountConnectorError error, Exception? inner = null)
        : base("account connector: " + error, inner)
    {
        Error = error;
    }

    public AccountConnectorError Error { get; }

    /// <summary>Maps the typed error of an IMAP login attempt. Only the server's wording is inspected; it is never logged.</summary>
    public static AccountConnectorError Classify(ImapException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Kind switch
        {
            ImapErrorKind.AuthenticationFailed or ImapErrorKind.CommandFailed => ClassifyText(error.ServerText),
            ImapErrorKind.Connection or ImapErrorKind.Timeout => AccountConnectorError.Network,
            _ => AccountConnectorError.Other,
        };
    }

    /// <summary>Maps the typed error of an SMTP login attempt.</summary>
    public static AccountConnectorError Classify(SmtpException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Kind switch
        {
            SmtpErrorKind.AuthenticationFailed or SmtpErrorKind.AuthenticationUnsupported => ClassifyText(error.ServerText),
            SmtpErrorKind.Connection or SmtpErrorKind.Timeout => AccountConnectorError.Network,
            _ => AccountConnectorError.Other,
        };
    }

    private static readonly string[] BlockedWords = ["disabled", "not enabled", "not allowed", "administrator", "admin"];

    /// <summary>IMAP-disabled is told by a server text that mentions IMAP together with a word of blocking.</summary>
    internal static AccountConnectorError ClassifyText(string text)
    {
        var lower = text.ToLowerInvariant();
        var mentionsImap = lower.Contains("imap", StringComparison.Ordinal);
        var blocked = BlockedWords.Any(word => lower.Contains(word, StringComparison.Ordinal));
        return mentionsImap && blocked ? AccountConnectorError.ImapDisabled : AccountConnectorError.WrongPassword;
    }
}

/// <summary>Checks an app password against Gmail and, once the app takes over, turns it into an account.</summary>
public interface IAccountConnector
{
    /// <summary>Opens IMAP and SMTP, logs in and out again. Throws only <see cref="AccountConnectorException"/> (or a cancellation).</summary>
    Task VerifyAsync(string email, string password, CancellationToken cancellationToken = default);

    /// <summary>Verifies, then stores the credential and adds the account.</summary>
    Task<Account> ConnectAsync(string email, string password, CancellationToken cancellationToken = default);
}

/// <summary>The live connector: IMAP and SMTP logins against Gmail to verify; the persistence is injected by <c>AppServices</c>.</summary>
public sealed class LiveAccountConnector : IAccountConnector
{
    /// <summary>Stores a verified account (password, row, colour, sync).</summary>
    public delegate Task<Account> Persist(string email, string password, CancellationToken cancellationToken);

    private static readonly TimeSpan VerifyDeadline = TimeSpan.FromSeconds(45);

    private readonly ImapEndpoint _imap;
    private readonly SmtpEndpoint _smtp;
    private readonly Persist? _persist;

    public LiveAccountConnector(Persist? persist = null, ImapEndpoint? imap = null, SmtpEndpoint? smtp = null)
    {
        _persist = persist;
        _imap = imap ?? new ImapEndpoint();
        _smtp = smtp ?? new SmtpEndpoint();
    }

    public async Task VerifyAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(email);
        ArgumentNullException.ThrowIfNull(password);
        var login = AppPasswordInput.NormalizedEmail(email);
        var secret = AppPasswordInput.Normalized(password);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(VerifyDeadline);
        try
        {
            await using var server = new MailKitGmailServer(_imap, login, () => secret, VerifyDeadline);
            await server.ListMailboxesAsync(limit.Token).ConfigureAwait(false);
            await server.CloseAsync().ConfigureAwait(false);
            await new MailKitSubmitter(_smtp, login, () => secret, VerifyDeadline).VerifyAsync(limit.Token).ConfigureAwait(false);
        }
        catch (ImapException error)
        {
            throw new AccountConnectorException(AccountConnectorException.Classify(error), error);
        }
        catch (SmtpException error)
        {
            throw new AccountConnectorException(AccountConnectorException.Classify(error), error);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AccountConnectorException(AccountConnectorError.Network);
        }
    }

    public async Task<Account> ConnectAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        await VerifyAsync(email, password, cancellationToken).ConfigureAwait(false);
        if (_persist is null)
        {
            throw new AccountConnectorException(AccountConnectorError.NotReady);
        }

        return await _persist(AppPasswordInput.NormalizedEmail(email), AppPasswordInput.Normalized(password), cancellationToken).ConfigureAwait(false);
    }
}
