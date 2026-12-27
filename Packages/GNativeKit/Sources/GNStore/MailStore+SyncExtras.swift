import Foundation
import GNCore
import GRDB

/// Additive queries the IMAP sync needs on top of the header APIs.
extension MailStore {
    /// The ids of the account's messages that carry `labelID` (the local side of a Trash or Spam diff).
    public func messageIDs(accountID: AccountID, labelID: String) async throws -> [String] {
        try await writer.read { db in
            try String.fetchAll(
                db,
                sql: """
                SELECT m.id FROM messages m JOIN message_labels l ON l.message_pk = m.pk
                WHERE m.account_id = ? AND l.label_id = ?
                """,
                arguments: [accountID.rawValue, labelID]
            )
        }
    }

    /// Sets the snippet of messages (known once their body was read) and refreshes their threads. Unknown ids are skipped.
    public func updateSnippets(accountID: AccountID, snippets: [String: String]) async throws {
        guard !snippets.isEmpty else { return }
        try await writer.write { db in
            var threads: Set<Int64> = []
            for (id, snippet) in snippets {
                guard let row = try Row.fetchOne(
                    db, sql: "SELECT pk, thread_pk FROM messages WHERE account_id = ? AND id = ?", arguments: [accountID.rawValue, id]
                ) else { continue }
                try db.execute(sql: "UPDATE messages SET snippet = ? WHERE pk = ?", arguments: [snippet, row["pk"] as Int64])
                try db.execute(sql: "UPDATE messages_fts SET snippet = ? WHERE rowid = ?", arguments: [snippet, row["pk"] as Int64])
                threads.insert(row["thread_pk"])
            }
            for thread in threads { try Self.refreshThread(db, pk: thread) }
        }
    }

    /// Forgets the All Mail UID of these messages (they moved to Trash or Spam, which are not in All Mail).
    public func clearAllMailUIDs(accountID: AccountID, messageIDs: [String]) async throws {
        try await writer.write { db in
            for id in messageIDs {
                try db.execute(sql: "UPDATE messages SET allmail_uid = NULL WHERE account_id = ? AND id = ?", arguments: [accountID.rawValue, id])
            }
        }
    }

    /// Replaces the attachment list of a message (known once its body was read) and refreshes its thread.
    public func setAttachments(accountID: AccountID, messageID: String, attachments: [Attachment]) async throws {
        try await writer.write { db in
            guard let row = try Row.fetchOne(
                db, sql: "SELECT pk, thread_pk FROM messages WHERE account_id = ? AND id = ?", arguments: [accountID.rawValue, messageID]
            ) else { return }
            try Self.storeAttachments(db, messagePK: row["pk"], attachments: attachments)
            // The parsed body is exact: it replaces what the header-time BODYSTRUCTURE guessed.
            try db.execute(
                sql: "UPDATE messages SET has_attachments = ? WHERE pk = ?",
                arguments: [attachments.contains { !$0.isInline }, row["pk"] as Int64]
            )
            try Self.refreshThread(db, pk: row["thread_pk"])
        }
    }
}
