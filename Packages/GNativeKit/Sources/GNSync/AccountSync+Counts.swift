import Foundation
import GNCore
import GNImap
import GNStore

/// The exact numbers of the sidebar: IMAP STATUS (MESSAGES, UNSEEN) of every system mailbox and, less often, of every user label.
extension AccountSync {
    /// Asks the server for the counts and stores them. Runs after each cycle that did something, and otherwise at most every
    /// `countsInterval`. While local actions are waiting to be uploaded the answers are not applied: the server has not seen them yet, so
    /// the optimistic numbers stay until the queue is empty.
    func refreshCounts(force: Bool) async {
        let now = clock.now()
        if !force, let last = lastCountsRefresh, now.timeIntervalSince(last) < config.countsInterval { return }
        var targets: [(key: String, mailbox: String)] = [
            (SystemLabel.inbox, names.inbox), (SystemLabel.draft, names.drafts), (SystemLabel.spam, names.spam),
            (SystemLabel.trash, names.trash), (SystemLabel.sent, names.sent), (MailStore.allMailCountKey, names.allMail),
        ]
        if lastLabelCountsRefresh.map({ now.timeIntervalSince($0) >= config.labelCountsInterval }) ?? true {
            lastLabelCountsRefresh = now
            for label in (try? await store.labels(accountID: accountID)) ?? [] where label.kind == .user { targets.append((label.id, label.id)) }
        }
        var counts: [String: MailboxCount] = [:]
        var failures = 0
        for target in targets {
            guard !Task.isCancelled, failures < 3 else { break }
            do {
                let answer = try await server.status(mailbox: target.mailbox)
                if let messages = answer.messages { counts[target.key] = MailboxCount(messages: messages, unread: answer.unseen ?? 0) }
                heartbeat.beat()
            } catch {
                failures += 1
            }
        }
        lastCountsRefresh = now
        guard !counts.isEmpty, !Task.isCancelled else { return }
        if let waiting = try? await store.pendingOperations(accountID: accountID), !waiting.isEmpty { return }
        if (try? await store.setMailboxCounts(accountID: accountID, counts: counts, now: now)) == true { emit(.countsChanged) }
    }

    /// The signed change an action makes to the counts of each label, from the messages' labels before it. Only the labels that have a
    /// number to show are of interest, but every label of the messages is returned: the store ignores those it has no count for.
    func countDeltas(messageIDs: [String], add: [String], remove: [String]) async -> [String: MailboxCount] {
        var deltas: [String: MailboxCount] = [:]
        for id in messageIDs {
            guard let message = try? await store.message(accountID: accountID, id: id) else { continue }
            let before = Set(message.labelIDs)
            let after = before.union(add).subtracting(remove)
            let wasUnread = before.contains(SystemLabel.unread)
            let isUnread = after.contains(SystemLabel.unread)
            for label in before.union(after) where label != SystemLabel.unread {
                let inBefore = before.contains(label), inAfter = after.contains(label)
                var delta = deltas[label] ?? MailboxCount(messages: 0, unread: 0)
                delta.messages += (inAfter ? 1 : 0) - (inBefore ? 1 : 0)
                delta.unread += (inAfter && isUnread ? 1 : 0) - (inBefore && wasUnread ? 1 : 0)
                deltas[label] = delta
            }
        }
        return deltas
    }
}
