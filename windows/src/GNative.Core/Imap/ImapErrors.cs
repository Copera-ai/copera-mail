using System.Net.Sockets;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;

namespace GNative.Core.Imap;

/// <summary>Where Gmail's IMAP lives.</summary>
public sealed record ImapEndpoint(string Host = "imap.gmail.com", int Port = 993, SecureSocketOptions Security = SecureSocketOptions.SslOnConnect, bool CheckRevocation = true);

/// <summary>MailKit's failures as <see cref="ImapException"/>s.</summary>
internal static class ImapErrors
{
    /// <summary>The typed error for <paramref name="error"/>, or <c>null</c> when it is a cancellation (which stays one).</summary>
    public static Exception Translate(Exception error)
    {
        switch (error)
        {
            case OperationCanceledException:
            case ImapException:
                return error;
            case AuthenticationException auth:
                return new ImapException(ImapErrorKind.AuthenticationFailed, ImapFailureCode.AuthenticationFailed, auth.Message, auth);
            case ImapCommandException command:
                return FromCommand(command);
            case SslHandshakeException:
            case ServiceNotConnectedException:
            case ServiceNotAuthenticatedException:
            case SocketException:
            case IOException:
            case ObjectDisposedException:
                return new ImapException(ImapErrorKind.Connection, inner: error);
            case TimeoutException:
                return new ImapException(ImapErrorKind.Timeout, inner: error);
            case ImapProtocolException protocol:
                return new ImapException(
                    protocol.InnerException is IOException or SocketException ? ImapErrorKind.Connection : ImapErrorKind.ProtocolViolation,
                    inner: protocol);
            default:
                return new ImapException(ImapErrorKind.ProtocolViolation, inner: error);
        }
    }

    private static ImapException FromCommand(ImapCommandException command)
    {
        var code = ImapFailureCode.Other;
        foreach (var item in command.ResponseCodes)
        {
            code = item.Type switch
            {
                ImapResponseCodeType.AuthenticationFailed => ImapFailureCode.AuthenticationFailed,
                ImapResponseCodeType.AuthorizationFailed => ImapFailureCode.AuthorizationFailed,
                ImapResponseCodeType.Unavailable => ImapFailureCode.Unavailable,
                ImapResponseCodeType.AlreadyExists => ImapFailureCode.AlreadyExists,
                ImapResponseCodeType.NonExistent => ImapFailureCode.NonExistent,
                _ => code,
            };
        }

        var kind = code == ImapFailureCode.AuthenticationFailed ? ImapErrorKind.AuthenticationFailed : ImapErrorKind.CommandFailed;
        return new ImapException(kind, code, command.ResponseText ?? string.Empty, command);
    }
}
