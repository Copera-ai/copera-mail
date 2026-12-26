import Foundation
import GNCore
import GNImap
import GNSmtp

/// How a failure is told to the UI and what the engine does next.
enum SyncFailure {
    case offline
    case loginExpired
    case rateLimited
    case transient(String)
    case permanent(String)

    init(_ error: any Error) {
        switch error {
        case let imap as IMAPError: self = Self.classify(imap)
        case let smtp as SMTPError: self = Self.classify(smtp)
        case let sync as SyncError:
            self = sync == .timedOut ? .transient("Timed out. Try again.") : .permanent("sync: \(sync)")
        default: self = .permanent(String(describing: type(of: error)))
        }
    }

    private static func classify(_ error: IMAPError) -> Self {
        switch error {
        case .authenticationFailed: .loginExpired
        case .connection: .offline
        case .timeout: .transient("Timed out. Try again.")
        case .protocolViolation: .transient("Unexpected answer from the server.")
        case let .commandFailed(code, text):
            if code == .unavailable || text.lowercased().contains("too many") || text.lowercased().contains("throttl") {
                .rateLimited
            } else if code == .authenticationFailed || code == .authorizationFailed {
                .loginExpired
            } else {
                .permanent("The server refused a command.")
            }
        }
    }

    private static func classify(_ error: SMTPError) -> Self {
        switch error {
        case .authenticationFailed, .authenticationUnsupported: .loginExpired
        case .connection: .offline
        case .timeout: .transient("Timed out. Try again.")
        case .transientFailure: .transient("The mail server asked to try again later.")
        case .messageTooLarge: .permanent("The message is too large.")
        case .rejectedRecipient: .permanent("A recipient was refused.")
        case .rejectedSender, .noRecipients, .permanentFailure, .protocolViolation: .permanent("The message was refused.")
        }
    }

    var isTransient: Bool {
        switch self {
        case .offline, .rateLimited, .transient: true
        case .loginExpired, .permanent: false
        }
    }

    var message: String {
        switch self {
        case .offline: "offline"
        case .loginExpired: "login expired"
        case .rateLimited: "rate limited"
        case let .transient(text), let .permanent(text): text
        }
    }
}

/// An error as the log may carry it: the type name and, for the typed ones, the case. Never a message that could quote the mailbox.
func logText(_ error: any Error) -> String {
    if let imap = error as? IMAPError {
        switch imap {
        case .authenticationFailed: return "imap: authentication failed"
        case .connection: return "imap: connection"
        case .timeout: return "imap: timeout"
        case .protocolViolation: return "imap: protocol violation"
        case .commandFailed: return "imap: command failed"
        }
    }
    if let sync = error as? SyncError { return "sync: \(sync)" }
    return GNLog.errorKind(error)
}
