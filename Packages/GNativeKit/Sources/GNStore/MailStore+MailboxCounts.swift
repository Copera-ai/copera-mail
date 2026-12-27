import Foundation
import GNCore
import GRDB

/// The exact size of one mailbox or label as the server reports it (IMAP STATUS MESSAGES and UNSEEN), in messages.
/// The same shape carries a signed local adjustment (see `adjustMailboxCounts`).
public struct MailboxCount: Sendable, Equatable {
    public var messages: Int
    public var unread: Int

    public init(messages: Int, unread: Int) {
        self.messages = messages
        self.unread = unread
    }
}

extension MailStore {
    /// Key of All Mail in `mailbox_counts` (it has no system label id).
    public static let allMailCountKey = "ALL_MAIL"

    /// The stored counts of the account, by label id (system label ids, `allMailCountKey`, or a user label's id).
    public func mailboxCounts(accountID: AccountID) async throws -> [String: MailboxCount] {
        try await writer.read { db in
            let rows = try Row.fetchAll(
                db, sql: "SELECT label_id, messages, unread FROM mailbox_counts WHERE account_id = ?", arguments: [accountID.rawValue]
            )
            return Dictionary(uniqueKeysWithValues: rows.map { ($0["label_id"] as String, MailboxCount(messages: $0["messages"], unread: $0["unread"])) })
        }
    }

    /// Replaces the stored counts of `counts.keys` with the server's numbers. Returns whether anything changed.
    @discardableResult
    public func setMailboxCounts(accountID: AccountID, counts: [String: MailboxCount], now: Date) async throws -> Bool {
        guard !counts.isEmpty else { return false }
        return try await writer.write { db in
            var changed = false
            for (label, count) in counts {
                let old = try Row.fetchOne(
                    db, sql: "SELECT messages, unread FROM mailbox_counts WHERE account_id = ? AND label_id = ?",
                    arguments: [accountID.rawValue, label]
                )
                if let old, (old["messages"] as Int) == count.messages, (old["unread"] as Int) == count.unread { continue }
                try db.execute(
                    sql: """
                    INSERT INTO mailbox_counts (account_id, label_id, messages, unread, updated_at) VALUES (?, ?, ?, ?, ?)
                    ON CONFLICT (account_id, label_id) DO UPDATE SET
                        messages = excluded.messages, unread = excluded.unread, updated_at = excluded.updated_at
                    """,
                    arguments: [accountID.rawValue, label, count.messages, count.unread, Int64(now.timeIntervalSince1970 * 1000)]
                )
                changed = true
            }
            return changed
        }
    }

    /// Adds a signed delta to the stored counts (a local edit before the next STATUS). Labels with no stored count are left alone:
    /// there is nothing to adjust until the server has answered once. Results never go below zero. Returns whether anything changed.
    @discardableResult
    public func adjustMailboxCounts(accountID: AccountID, deltas: [String: MailboxCount]) async throws -> Bool {
        let nonZero = deltas.filter { $0.value.messages != 0 || $0.value.unread != 0 }
        guard !nonZero.isEmpty else { return false }
        return try await writer.write { db in
            var changed = false
            for (label, delta) in nonZero {
                try db.execute(
                    sql: """
                    UPDATE mailbox_counts SET messages = MAX(0, messages + ?), unread = MAX(0, unread + ?)
                    WHERE account_id = ? AND label_id = ?
                    """,
                    arguments: [delta.messages, delta.unread, accountID.rawValue, label]
                )
                if db.changesCount > 0 { changed = true }
            }
            return changed
        }
    }
}
