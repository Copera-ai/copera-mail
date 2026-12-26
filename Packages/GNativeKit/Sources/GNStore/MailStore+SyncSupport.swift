import Foundation
import GNCore
import GRDB

/// Small queries the sync engine needs on top of the base store API.
extension MailStore {
    /// Puts a send back in the queue after an attempt that did not complete. `refundAttempt` gives back the attempt
    /// `beginAttempt` counted (used when the request provably never left the Mac: offline).
    public func requeueSend(id: Int64, sendAt: Date, error: String?, uncertain: Bool, refundAttempt: Bool, now: Date = Date()) async throws {
        let ms = Int64((sendAt.timeIntervalSince1970 * 1000).rounded())
        let nowMS = Int64((now.timeIntervalSince1970 * 1000).rounded())
        try await writer.write { db in
            try db.execute(
                sql: """
                UPDATE sends SET state = 'pending', send_at = ?, uncertain = ?, last_error = ?,
                    attempts = CASE WHEN ? THEN MAX(attempts - 1, 0) ELSE attempts END, updated_at = ?
                WHERE id = ? AND state IN ('pending', 'sending', 'failed')
                """,
                arguments: [ms, uncertain, error, refundAttempt, nowMS, id]
            )
        }
    }

    /// After a crash: sends left in `sending` may or may not have left, so they go back to `pending` marked uncertain.
    public func recoverInterruptedSends() async throws {
        try await writer.write { db in
            try db.execute(sql: "UPDATE sends SET state = 'pending', uncertain = 1 WHERE state = 'sending'")
        }
    }

    /// Drafts the sync still has to push: edited since the last upload, never uploaded, or discarded (remote delete pending).
    public func draftsNeedingSync(accountID: AccountID) async throws -> [Draft] {
        try await writer.read { db in
            try Row.fetchAll(
                db,
                sql: "SELECT * FROM drafts WHERE account_id = ? AND (sync_state != 'synced' OR discarded = 1) ORDER BY updated_at, id",
                arguments: [accountID.rawValue]
            ).map(Self.draft(from:))
        }
    }
}
