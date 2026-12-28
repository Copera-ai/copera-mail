import Foundation
import GNCore
import Synchronization

/// New mail in an account's Inbox: the conversations that got it. Sent when the messages arrive and again when the sync has stored
/// their full bodies, so the reader can prepare their documents. Thread ids only; nothing about the content.
public struct MailArrival: Sendable, Equatable {
    public var accountID: AccountID
    public var threadIDs: [String]

    public init(accountID: AccountID, threadIDs: [String]) {
        self.accountID = accountID
        self.threadIDs = threadIDs
    }
}

/// Fans new-mail arrivals out to every subscriber, and remembers which threads are still waiting for their full body so the
/// `threadsChanged` that follows is reported once for them (and a backfill's `threadsChanged` never is).
final class ArrivalHub: Sendable {
    private struct State {
        var continuations: [UUID: AsyncStream<MailArrival>.Continuation] = [:]
        var waiting: [AccountID: [String]] = [:]
    }

    private static let waitingLimit = 50
    private let state = Mutex(State())

    func stream() -> AsyncStream<MailArrival> {
        AsyncStream { continuation in
            let id = UUID()
            state.withLock { $0.continuations[id] = continuation }
            continuation.onTermination = { [weak self] _ in
                self?.state.withLock { _ = $0.continuations.removeValue(forKey: id) }
            }
        }
    }

    /// Messages arrived: report their threads now and wait for the stored full bodies.
    func arrived(_ threadIDs: [String], account: AccountID) {
        guard !threadIDs.isEmpty else { return }
        let targets: [AsyncStream<MailArrival>.Continuation] = state.withLock { state in
            var list = state.waiting[account, default: []]
            for id in threadIDs where !list.contains(id) { list.append(id) }
            state.waiting[account] = Array(list.suffix(Self.waitingLimit))
            return Array(state.continuations.values)
        }
        for continuation in targets { continuation.yield(MailArrival(accountID: account, threadIDs: threadIDs)) }
    }

    /// Threads changed: the ones that were waiting for a body are reported once more and stop waiting.
    func changed(_ threadIDs: [String], account: AccountID) {
        let (ready, targets): ([String], [AsyncStream<MailArrival>.Continuation]) = state.withLock { state in
            let waiting = state.waiting[account] ?? []
            let ready = waiting.filter { threadIDs.contains($0) }
            guard !ready.isEmpty else { return ([], []) }
            state.waiting[account] = waiting.filter { !ready.contains($0) }
            return (ready, Array(state.continuations.values))
        }
        for continuation in targets { continuation.yield(MailArrival(accountID: account, threadIDs: ready)) }
    }
}

extension AppServices {
    /// Conversations that just got new Inbox mail, and again once their full bodies are stored. Local use only (the reader's prebuild).
    public nonisolated var mailArrivals: AsyncStream<MailArrival> { arrivalHub.stream() }
}
