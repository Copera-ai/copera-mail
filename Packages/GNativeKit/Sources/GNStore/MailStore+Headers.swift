import Foundation
import GNCore
import GRDB

/// What an IMAP header fetch of [Gmail]/All Mail gives for one message (UID, FLAGS, X-GM-MSGID/THRID/LABELS, INTERNALDATE,
/// size and a few header fields). `messageID` / `threadID` are the lowercase hex of X-GM-MSGID / X-GM-THRID.
public struct MessageHeaderRecord: Hashable, Sendable {
    /// The message's UID in [Gmail]/All Mail; `nil` for a message that only sits in Trash or Spam (they are not in All Mail).
    public var allmailUID: UInt32?
    public var messageID: String
    public var threadID: String
    public var internalDate: Date
    public var sizeEstimate: Int
    public var subject: String
    public var from: EmailAddress?
    public var to: [EmailAddress]
    public var cc: [EmailAddress]
    public var replyTo: [EmailAddress]
    public var dateHeader: Date?
    public var rfcMessageID: String?
    public var inReplyTo: String?
    public var references: [String]
    public var listID: String?
    public var snippet: String
    /// Label ids as the store keeps them: system ids (`INBOX`, `SENT`...) and user labels by IMAP name, plus `UNREAD`
    /// (no \\Seen) and `STARRED` (\\Flagged).
    public var labelIDs: [String]
    /// From the `BODYSTRUCTURE` fetched with the headers: the message has a part that is an attachment.
    public var hasAttachments: Bool

    public init(
        allmailUID: UInt32?,
        messageID: String,
        threadID: String,
        internalDate: Date,
        sizeEstimate: Int = 0,
        subject: String = "",
        from: EmailAddress? = nil,
        to: [EmailAddress] = [],
        cc: [EmailAddress] = [],
        replyTo: [EmailAddress] = [],
        dateHeader: Date? = nil,
        rfcMessageID: String? = nil,
        inReplyTo: String? = nil,
        references: [String] = [],
        listID: String? = nil,
        snippet: String = "",
        labelIDs: [String] = [],
        hasAttachments: Bool = false
    ) {
        self.allmailUID = allmailUID
        self.messageID = messageID
        self.threadID = threadID
        self.internalDate = internalDate
        self.sizeEstimate = sizeEstimate
        self.subject = subject
        self.from = from
        self.to = to
        self.cc = cc
        self.replyTo = replyTo
        self.dateHeader = dateHeader
        self.rfcMessageID = rfcMessageID
        self.inReplyTo = inReplyTo
        self.references = references
        self.listID = listID
        self.snippet = snippet
        self.labelIDs = labelIDs
        self.hasAttachments = hasAttachments
    }
}

/// What `upsertHeaders` did.
public struct HeaderUpsertSummary: Hashable, Sendable {
    /// Messages the store had not seen (new mail, for notifications and login-code detection).
    public var insertedMessageIDs: [String]
    /// Records for messages already stored: their UID and labels were refreshed, their headers kept.
    public var updatedCount: Int
    public var threadIDs: Set<String>

    public init(insertedMessageIDs: [String], updatedCount: Int, threadIDs: Set<String>) {
        self.insertedMessageIDs = insertedMessageIDs
        self.updatedCount = updatedCount
        self.threadIDs = threadIDs
    }
}

/// A label change of the message at `allmailUID`.
public struct LabelDelta: Hashable, Sendable {
    public var allmailUID: UInt32
    public var add: [String]
    public var remove: [String]

    public init(allmailUID: UInt32, add: [String] = [], remove: [String] = []) {
        self.allmailUID = allmailUID
        self.add = add
        self.remove = remove
    }
}

/// Store APIs for the IMAP sync, keyed by the UID in [Gmail]/All Mail.
extension MailStore {
    // MARK: Header batches

    /// Stores a batch of headers in one transaction: messages, labels, thread aggregation (summary, participants, per-label
    /// counters), search index and harvested contacts. Known messages only get their UID and labels refreshed.
    @discardableResult
    public func upsertHeaders(accountID: AccountID, records: [MessageHeaderRecord]) async throws -> HeaderUpsertSummary {
        try await writer.write { db in
            try Self.requireAccount(db, accountID)
            return try Self.upsertHeaders(db, accountID: accountID, records: records)
        }
    }

    private static func upsertHeaders(_ db: Database, accountID: AccountID, records: [MessageHeaderRecord]) throws -> HeaderUpsertSummary {
        let account = accountID.rawValue
        let threadInsert = try db.cachedStatement(sql: "INSERT INTO threads (account_id, id) VALUES (?, ?) ON CONFLICT(account_id, id) DO NOTHING")
        let uidRelease = try db.cachedStatement(sql: "UPDATE messages SET allmail_uid = NULL WHERE account_id = ? AND allmail_uid = ? AND id != ?")
        let messageUpdate = try db.cachedStatement(sql: """
        UPDATE messages SET allmail_uid = ?, thread_pk = ?, has_attachments = MAX(has_attachments, ?) WHERE pk = ?
        """)
        let messageInsert = try db.cachedStatement(sql: """
        INSERT INTO messages (account_id, id, thread_pk, internal_date, allmail_uid, size_estimate, snippet, subject, from_name, from_email,
            to_json, cc_json, reply_to_json, date_header, rfc_message_id, in_reply_to, references_json, list_id, has_attachments)
        VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
        """)
        let labelDelete = try db.cachedStatement(sql: "DELETE FROM message_labels WHERE message_pk = ?")
        let labelInsert = try db.cachedStatement(
            sql: "INSERT INTO message_labels (message_pk, label_id, account_id, internal_date) VALUES (?, ?, ?, ?)"
        )
        let ftsInsert = try db.cachedStatement(
            sql: "INSERT INTO messages_fts (rowid, subject, sender, recipients, snippet, body) VALUES (?, ?, ?, ?, ?, '')"
        )

        // One lookup per kind for the whole batch (500 records would otherwise run 1 500 point queries).
        var threadPKs = try lookup(db, table: "threads", key: "id", account: account, values: Set(records.map(\.threadID))).mapValues(\.pk)
        let known = try lookup(db, table: "messages", key: "id", account: account, values: Set(records.map(\.messageID)))
        let usedUIDs = try uidOwners(db, account: account, uids: records.compactMap(\.allmailUID))
        var touched: Set<Int64> = []
        var inserted: [String] = []
        var updated = 0
        var tally: [String: (address: EmailAddress, count: Int)] = [:]
        var newest: Int64 = 0
        for record in records {
            let threadPK: Int64
            if let cached = threadPKs[record.threadID] {
                threadPK = cached
            } else {
                try threadInsert.execute(arguments: [account, record.threadID])
                threadPK = db.lastInsertedRowID
                threadPKs[record.threadID] = threadPK
            }
            touched.insert(threadPK)
            let date = ms(record.internalDate)
            let uid = record.allmailUID.map { Int64($0) }
            if let allmailUID = record.allmailUID, let owner = usedUIDs[allmailUID], owner != record.messageID {
                try uidRelease.execute(arguments: [account, Int64(allmailUID), record.messageID])
            }
            let messagePK: Int64
            if let existing = known[record.messageID] {
                messagePK = existing.pk
                if existing.threadPK != threadPK { touched.insert(existing.threadPK) }
                try messageUpdate.execute(arguments: [uid, threadPK, record.hasAttachments, messagePK])
                try labelDelete.execute(arguments: [messagePK])
                updated += 1
            } else {
                try messageInsert.execute(arguments: [
                    account, record.messageID, threadPK, date, uid, record.sizeEstimate, record.snippet, record.subject,
                    record.from?.name, record.from?.email, encode(record.to), encode(record.cc), encode(record.replyTo),
                    record.dateHeader.map(ms), record.rfcMessageID, record.inReplyTo, encode(record.references), record.listID,
                    record.hasAttachments,
                ])
                messagePK = db.lastInsertedRowID
                inserted.append(record.messageID)
                try indexNew(ftsInsert, db: db, pk: messagePK, record: record)
                for address in ([record.from].compactMap { $0 } + record.to + record.cc) where !address.email.isEmpty {
                    let key = address.email.lowercased()
                    let previous = tally[key]
                    tally[key] = (address.name == nil ? (previous?.address ?? address) : address, (previous?.count ?? 0) + 1)
                }
                newest = max(newest, date)
            }
            for label in Set(record.labelIDs) {
                try labelInsert.execute(arguments: [messagePK, label, account, date])
            }
        }
        if !tally.isEmpty { try addContacts(db, accountID: accountID, tally: tally, seenAt: newest) }
        for thread in touched { try refreshThread(db, pk: thread) }
        return HeaderUpsertSummary(insertedMessageIDs: inserted, updatedCount: updated, threadIDs: Set(threadPKs.keys))
    }

    /// `pk` and (for messages) `thread_pk` of the rows whose `key` is one of `values`, in chunks.
    private static func lookup(
        _ db: Database,
        table: String,
        key: String,
        account: String,
        values: Set<String>
    ) throws -> [String: (pk: Int64, threadPK: Int64)] {
        var found: [String: (pk: Int64, threadPK: Int64)] = [:]
        let column = table == "messages" ? "thread_pk" : "pk"
        let all = Array(values)
        for start in stride(from: 0, to: all.count, by: 500) {
            let chunk = Array(all[start..<min(start + 500, all.count)])
            let rows = try Row.fetchCursor(
                db,
                sql: "SELECT \(key), pk, \(column) FROM \(table) WHERE account_id = ? AND \(key) IN (\(databaseQuestionMarks(count: chunk.count)))",
                arguments: makeArguments([account] + chunk.map { Optional($0) as (any DatabaseValueConvertible)? })
            )
            while let row = try rows.next() { found[row[0]] = (row[1], row[2]) }
        }
        return found
    }

    /// Message id that currently holds each of these All Mail UIDs.
    private static func uidOwners(_ db: Database, account: String, uids: [UInt32]) throws -> [UInt32: String] {
        var found: [UInt32: String] = [:]
        for start in stride(from: 0, to: uids.count, by: 500) {
            let chunk = uids[start..<min(start + 500, uids.count)].map { Int64($0) }
            let rows = try Row.fetchCursor(
                db,
                sql: "SELECT allmail_uid, id FROM messages WHERE account_id = ? AND allmail_uid IN (\(databaseQuestionMarks(count: chunk.count)))",
                arguments: makeArguments([account] + chunk.map { Optional($0) as (any DatabaseValueConvertible)? })
            )
            while let row = try rows.next() { found[UInt32(truncatingIfNeeded: row[0] as Int64)] = row[1] }
        }
        return found
    }

    /// Search rows of a message that was just inserted (nothing to delete first). CJK text also goes to the trigram table.
    private static func indexNew(_ statement: Statement, db: Database, pk: Int64, record: MessageHeaderRecord) throws {
        let sender = [record.from?.name, record.from?.email].compactMap { $0 }.joined(separator: " ")
        let recipients = (record.to + record.cc).map { [$0.name, $0.email].compactMap { $0 }.joined(separator: " ") }.joined(separator: " ")
        let columns = [record.subject, sender, recipients, record.snippet]
        try statement.execute(arguments: makeArguments([pk] + columns.map { Optional($0) as (any DatabaseValueConvertible)? }))
        if columns.contains(where: containsCJK) {
            try indexRow(db, pk: pk, columns: columns, bodyText: nil)
        }
    }

    // MARK: Deltas

    /// Applies label deltas keyed by All Mail UID (a CONDSTORE change, or a local action replayed). Unknown UIDs are skipped.
    /// Returns the deltas that changed something, by message id.
    @discardableResult
    public func applyLabelDeltas(accountID: AccountID, deltas: [LabelDelta]) async throws -> [OperationChange] {
        try await writer.write { db in
            let ids = try Self.messageIDs(db, accountID: accountID, uids: deltas.map(\.allmailUID))
            let changes = deltas.compactMap { delta in
                ids[delta.allmailUID].map { OperationChange(messageID: $0, add: delta.add, remove: delta.remove) }
            }
            return try Self.applyLabelChanges(db, accountID: accountID, changes: changes)
        }
    }

    /// Makes the labels of each message equal to the given set (what FETCH FLAGS X-GM-LABELS returns for changed messages).
    /// Unknown UIDs are skipped. Returns the deltas that changed something, by message id.
    @discardableResult
    public func setLabels(accountID: AccountID, labelsByUID: [UInt32: [String]]) async throws -> [OperationChange] {
        try await writer.write { db in
            let ids = try Self.messageIDs(db, accountID: accountID, uids: Array(labelsByUID.keys))
            var changes: [OperationChange] = []
            for (uid, labels) in labelsByUID {
                guard let id = ids[uid] else { continue }
                let current = Set(try String.fetchAll(
                    db,
                    sql: "SELECT l.label_id FROM message_labels l JOIN messages m ON m.pk = l.message_pk WHERE m.account_id = ? AND m.id = ?",
                    arguments: [accountID.rawValue, id]
                ))
                let wanted = Set(labels)
                changes.append(OperationChange(messageID: id, add: Array(wanted.subtracting(current)), remove: Array(current.subtracting(wanted))))
            }
            return try Self.applyLabelChanges(db, accountID: accountID, changes: changes.filter { !$0.isEmpty })
        }
    }

    /// Deletes the messages at these All Mail UIDs (expunged remotely) and refreshes their threads. Returns how many existed.
    @discardableResult
    public func deleteMessages(accountID: AccountID, allmailUIDs: Set<UInt32>) async throws -> Int {
        let deleted = try await writer.write { db in
            let ids = try Self.messageIDs(db, accountID: accountID, uids: Array(allmailUIDs))
            var threads: Set<Int64> = []
            for id in ids.values {
                if let thread = try Int64.fetchOne(
                    db,
                    sql: "SELECT thread_pk FROM messages WHERE account_id = ? AND id = ?",
                    arguments: [accountID.rawValue, id]
                ) { threads.insert(thread) }
                try db.execute(sql: "DELETE FROM messages WHERE account_id = ? AND id = ?", arguments: [accountID.rawValue, id])
            }
            for thread in threads { try Self.refreshThread(db, pk: thread) }
            return ids.count
        }
        try await purgeTrashedBlobs()
        return deleted
    }

    // MARK: UID lookups

    /// Every All Mail UID the account has stored, ascending (the local side of the expunge diff).
    public func allMailUIDs(accountID: AccountID) async throws -> [UInt32] {
        try await writer.read { db in
            try Int64.fetchAll(
                db,
                sql: "SELECT allmail_uid FROM messages WHERE account_id = ? AND allmail_uid IS NOT NULL ORDER BY allmail_uid",
                arguments: [accountID.rawValue]
            ).map { UInt32(truncatingIfNeeded: $0) }
        }
    }

    /// The All Mail UID of each message id that has one (to replay a journal entry on the server).
    public func allMailUIDs(accountID: AccountID, messageIDs: [String]) async throws -> [String: UInt32] {
        try await writer.read { db in
            var found: [String: UInt32] = [:]
            for id in messageIDs {
                if let uid = try Int64.fetchOne(
                    db,
                    sql: "SELECT allmail_uid FROM messages WHERE account_id = ? AND id = ? AND allmail_uid IS NOT NULL",
                    arguments: [accountID.rawValue, id]
                ) { found[id] = UInt32(truncatingIfNeeded: uid) }
            }
            return found
        }
    }

    /// Label id to IMAP special-use role (`inbox`, `sent`, `drafts`, `trash`, `spam`, `starred`, `important`, `all`) for the labels that have one.
    public func systemRoles(accountID: AccountID) async throws -> [String: String] {
        try await writer.read { db in
            var roles: [String: String] = [:]
            for row in try Row.fetchAll(
                db,
                sql: "SELECT id, system_role FROM labels WHERE account_id = ? AND system_role IS NOT NULL",
                arguments: [accountID.rawValue]
            ) { roles[row["id"]] = row["system_role"] }
            return roles
        }
    }

    private static func messageIDs(_ db: Database, accountID: AccountID, uids: [UInt32]) throws -> [UInt32: String] {
        var found: [UInt32: String] = [:]
        let statement = try db.cachedStatement(sql: "SELECT id FROM messages WHERE account_id = ? AND allmail_uid = ?")
        for uid in uids {
            if let id = try String.fetchOne(statement, arguments: [accountID.rawValue, Int64(uid)]) { found[uid] = id }
        }
        return found
    }
}
