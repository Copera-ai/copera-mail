namespace GNative.Core.Smtp;

/// <summary>Why a submission failed, in the terms the sync engine reacts to.</summary>
public enum SmtpErrorKind
{
    AuthenticationFailed,
    AuthenticationUnsupported,
    Connection,
    Timeout,

    /// <summary>A 4xx answer: try again later.</summary>
    TransientFailure,
    MessageTooLarge,
    RejectedRecipient,
    RejectedSender,
    NoRecipients,
    PermanentFailure,
    ProtocolViolation,
}

/// <summary>A typed submission failure. The message names only the kind; the server's text (which can quote an address) stays in <see cref="ServerText"/> and out of logs.</summary>
public sealed class SmtpException : Exception
{
    public SmtpException(SmtpErrorKind kind, string serverText = "", Exception? inner = null)
        : base("smtp: " + kind, inner)
    {
        Kind = kind;
        ServerText = serverText;
    }

    public SmtpErrorKind Kind { get; }

    public string ServerText { get; }
}

/// <summary>Where Gmail's submission server lives.</summary>
public sealed record SmtpEndpoint(string Host = "smtp.gmail.com", int Port = 465, MailKit.Security.SecureSocketOptions Security = MailKit.Security.SecureSocketOptions.SslOnConnect, bool CheckRevocation = true);
