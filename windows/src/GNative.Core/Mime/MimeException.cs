namespace GNative.Core.Mime;

/// <summary>Why a message could not be read or built.</summary>
public enum MimeErrorKind
{
    /// <summary>The bytes are not an RFC 5322 message (no recognizable headers).</summary>
    NotAMessage,

    /// <summary>The <c>raw</c> field or a part's <c>data</c> is not valid base64url.</summary>
    InvalidBase64,

    /// <summary>The Gmail <c>payload</c> JSON does not have the expected shape.</summary>
    InvalidPayload,

    /// <summary>No part with this id (or the part is a container).</summary>
    PartNotFound,

    /// <summary>An e-mail address that cannot go in a header safely.</summary>
    InvalidAddress,

    /// <summary>The message to build lacks something essential.</summary>
    Incomplete,
}

/// <summary>Failure while reading or building a message (mirrors the Swift <c>MimeError</c> cases).</summary>
public sealed class MimeException : Exception
{
    public MimeException()
        : this(MimeErrorKind.Incomplete, string.Empty)
    {
    }

    public MimeException(string message)
        : this(MimeErrorKind.Incomplete, message)
    {
    }

    public MimeException(string message, Exception innerException)
        : base(message, innerException)
    {
        Kind = MimeErrorKind.Incomplete;
        Detail = message;
    }

    public MimeException(MimeErrorKind kind, string detail = "")
        : base(kind + (detail.Length == 0 ? string.Empty : ": " + detail))
    {
        Kind = kind;
        Detail = detail;
    }

    public MimeErrorKind Kind { get; }

    /// <summary>The case's payload (part id, address, reason); empty when the case has none.</summary>
    public string Detail { get; }
}
