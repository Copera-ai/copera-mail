import Foundation

/// Typed errors of the SMTP client. Replies are carried as their code and text; nothing here ever holds credentials.
public enum SMTPError: Error, Sendable, Equatable {
    /// Transport trouble: could not connect, TLS failure, the peer closed the connection.
    case connection(String)
    /// The server did not answer in time. The connection is closed afterwards.
    case timeout
    /// The server refused the credentials (535, 534, 530 ...). With Gmail this is the wrong or revoked App Password.
    case authenticationFailed(String)
    /// The server offers neither AUTH PLAIN nor AUTH LOGIN.
    case authenticationUnsupported
    /// MAIL FROM was refused.
    case rejectedSender(String)
    /// RCPT TO was refused for `address` (unknown mailbox, policy, malformed address).
    case rejectedRecipient(address: String, reply: String)
    /// The message exceeds the server's limit (EHLO SIZE, or a 552 reply). `limit` is the advertised maximum when known.
    case messageTooLarge(limit: Int?)
    /// A 4xx reply: try again later.
    case transientFailure(code: Int, text: String)
    /// Any other 5xx reply.
    case permanentFailure(code: Int, text: String)
    /// The submitted message has no recipient.
    case noRecipients
    /// The server sent something that is not SMTP.
    case protocolViolation(String)
}
