import Foundation

/// Typed errors of the IMAP client.
public enum IMAPError: Error, Sendable, Equatable {
    /// The server refused the credentials (tagged NO on LOGIN, usually with `[AUTHENTICATIONFAILED]`).
    case authenticationFailed(String)
    /// Transport trouble: could not connect, TLS failure, the peer closed the connection.
    case connection(String)
    /// A command or the connection attempt did not finish in time. The connection is closed afterwards.
    case timeout
    /// The server sent something the parser or the state machine cannot make sense of.
    case protocolViolation(String)
    /// A tagged NO or BAD for a command.
    case commandFailed(code: IMAPResponseCode?, text: String)
}
