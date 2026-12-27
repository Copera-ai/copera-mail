using System.Net.Sockets;
using GNative.Core.Imap;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace GNative.Core.Smtp;

/// <summary>
/// <see cref="IMailSubmitting"/> over MailKit: one connection per message (AUTH PLAIN on 465), the envelope sender is the account
/// address and the envelope recipients are the ones the caller lists (Bcc included).
/// </summary>
public sealed class MailKitSubmitter : IMailSubmitting
{
    private readonly SmtpEndpoint _endpoint;
    private readonly string _email;
    private readonly Func<string> _password;
    private readonly TimeSpan _timeout;

    public MailKitSubmitter(SmtpEndpoint endpoint, string email, Func<string> password, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(email);
        ArgumentNullException.ThrowIfNull(password);
        _endpoint = endpoint;
        _email = email;
        _password = password;
        _timeout = timeout ?? TimeSpan.FromSeconds(60);
    }

    public async Task SendAsync(string sender, IReadOnlyList<string> recipients, byte[] data, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(recipients);
        ArgumentNullException.ThrowIfNull(data);
        if (recipients.Count == 0)
        {
            throw new SmtpException(SmtpErrorKind.NoRecipients);
        }

        try
        {
            using var stream = new MemoryStream(data, writable: false);
            var message = await MimeMessage.LoadAsync(stream, cancellationToken).ConfigureAwait(false);
            using var client = await ConnectAsync(cancellationToken).ConfigureAwait(false);
            await client.SendAsync(
                new SendRequest(message, MailboxAddress.Parse(sender), recipients.Select(address => MailboxAddress.Parse(address))),
                cancellationToken).ConfigureAwait(false);
            await DisconnectQuietlyAsync(client).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw error as SmtpException ?? Translate(error);
        }
    }

    /// <summary>Logs in and out again; throws <see cref="SmtpException"/>.</summary>
    public async Task VerifyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var client = await ConnectAsync(cancellationToken).ConfigureAwait(false);
            await DisconnectQuietlyAsync(client).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw error as SmtpException ?? Translate(error);
        }
    }

    private async Task<SmtpClient> ConnectAsync(CancellationToken cancellationToken)
    {
        var client = new SmtpClient { Timeout = checked((int)_timeout.TotalMilliseconds), CheckCertificateRevocation = _endpoint.CheckRevocation };
        try
        {
            await client.ConnectAsync(_endpoint.Host, _endpoint.Port, _endpoint.Security, cancellationToken).ConfigureAwait(false);
            await client.AuthenticateAsync(_email, _password(), cancellationToken).ConfigureAwait(false);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task DisconnectQuietlyAsync(SmtpClient client)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await client.DisconnectAsync(quit: true, limit.Token).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The message is sent: a failure to say goodbye changes nothing.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Dropped.
        }
    }

    internal static SmtpException Translate(Exception error) => error switch
    {
        SmtpException typed => typed,
        AuthenticationException auth => new SmtpException(SmtpErrorKind.AuthenticationFailed, auth.Message, auth),
        SmtpCommandException command => FromCommand(command),
        SslHandshakeException or ServiceNotConnectedException or ServiceNotAuthenticatedException or SocketException or IOException or ObjectDisposedException
            => new SmtpException(SmtpErrorKind.Connection, inner: error),
        TimeoutException => new SmtpException(SmtpErrorKind.Timeout, inner: error),
        FormatException => new SmtpException(SmtpErrorKind.RejectedRecipient, inner: error),
        NotSupportedException => new SmtpException(SmtpErrorKind.AuthenticationUnsupported, inner: error),
        _ => new SmtpException(SmtpErrorKind.ProtocolViolation, inner: error),
    };

    private static SmtpException FromCommand(SmtpCommandException command)
    {
        var status = (int)command.StatusCode;
        var kind = command.ErrorCode switch
        {
            SmtpErrorCode.RecipientNotAccepted => SmtpErrorKind.RejectedRecipient,
            SmtpErrorCode.SenderNotAccepted => SmtpErrorKind.RejectedSender,
            _ when status == 552 => SmtpErrorKind.MessageTooLarge,
            _ when status is 530 or 534 or 535 => SmtpErrorKind.AuthenticationFailed,
            _ when status is >= 400 and < 500 => SmtpErrorKind.TransientFailure,
            _ when status >= 500 => SmtpErrorKind.PermanentFailure,
            _ => SmtpErrorKind.ProtocolViolation,
        };
        if (kind is SmtpErrorKind.RejectedRecipient or SmtpErrorKind.RejectedSender && status is >= 400 and < 500)
        {
            kind = SmtpErrorKind.TransientFailure;
        }

        return new SmtpException(kind, command.Message, command);
    }
}
