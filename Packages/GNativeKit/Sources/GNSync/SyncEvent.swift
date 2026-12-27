import Foundation
import GNCore

/// What the sync reports to the UI. Every event carries the account it belongs to (the type makes it impossible
/// to build one without), and none of them selects anything: the UI decides what to show.
public struct SyncEvent: Sendable, Equatable {
    public let accountID: AccountID
    public let kind: Kind

    public init(accountID: AccountID, kind: Kind) {
        self.accountID = accountID
        self.kind = kind
    }

    public enum Kind: Sendable, Equatable {
        /// Threads written, changed or removed in the store.
        case threadsChanged([String])
        case labelsChanged
        /// The exact mailbox counts changed (a STATUS answer, or a local edit adjusted them).
        case countsChanged
        /// Messages that arrived since the last cycle and are unread in the Inbox (for notifications).
        case newMessages([NewMessage])
        /// "Syncing \(done) of \(total)".
        case progress(done: Int, total: Int)
        case status(AccountSyncStatus)
        /// An action the user took was refused for good; its local effect has been reverted.
        case actionFailed(operationID: Int64, kind: OperationKind, message: String)
        case send(SendUpdate)
        /// Snoozed threads came back to the Inbox.
        case snoozeWoke(threadIDs: [String])
    }
}

public struct NewMessage: Sendable, Equatable {
    public var messageID: String
    public var threadID: String
    public var senderName: String?
    public var senderEmail: String?
    public var subject: String
    public var snippet: String
    /// The start of the message as plain text (login-code detection reads it; never shown or logged).
    public var bodyText: String
    public var receivedAt: Date
}

public enum AccountSyncStatus: Sendable, Equatable {
    case idle(lastSync: Date?)
    case syncing
    /// No connection; the engine keeps trying and the queues wait.
    case offline(lastSync: Date?)
    /// Only a new app password fixes this.
    case loginExpired
    case failed(message: String, retryable: Bool)
}

public struct SendUpdate: Sendable, Equatable {
    public enum Phase: Sendable, Equatable {
        /// Inside the undo window (or waiting for its scheduled time).
        case pending(sendAt: Date)
        case sending
        /// The request did not leave (offline) or was refused for rate; it will go out by itself.
        case waiting(retryAt: Date)
        case sent(messageID: String, threadID: String, late: Bool)
        case failed(message: String, retryable: Bool)
        case cancelled
    }

    public var sendID: Int64
    public var draftID: String
    public var phase: Phase
}

public enum SyncError: Error, Sendable, Equatable {
    case invalid(String)
    case accountNotFound
    /// An operation did not finish (or show any sign of life) in its time; it was abandoned so the UI never waits on it for good.
    case timedOut
}

/// The engine's clock, injectable for tests.
public struct SyncClock: Sendable {
    public var now: @Sendable () -> Date
    public var sleep: @Sendable (TimeInterval) async throws -> Void

    public init(now: @escaping @Sendable () -> Date, sleep: @escaping @Sendable (TimeInterval) async throws -> Void) {
        self.now = now
        self.sleep = sleep
    }

    public static let system = SyncClock(now: { Date() }, sleep: { try await Task.sleep(for: .seconds($0)) })
}
