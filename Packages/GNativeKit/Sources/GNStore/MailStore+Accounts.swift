import Foundation
import GNCore
import GRDB

extension MailStore {
    // MARK: Accounts

    /// Inserts or updates an account (matched by its stable id).
    public func save(account: Account) async throws {
        try await writer.write { db in
            try db.execute(
                sql: """
                INSERT INTO accounts (id, email, name, provider, position, created_at) VALUES (?, ?, ?, ?, ?, ?)
                ON CONFLICT(id) DO UPDATE SET email = excluded.email, name = excluded.name, provider = excluded.provider,
                    position = excluded.position
                """,
                arguments: [account.id.rawValue, account.email, account.name, account.provider.rawValue, account.position, Self.ms(account.createdAt)]
            )
        }
    }

    public func accounts() async throws -> [Account] {
        try await writer.read { db in
            try Row.fetchAll(db, sql: "SELECT * FROM accounts ORDER BY position, created_at, id").map(Self.account(from:))
        }
    }

    public func account(id: AccountID) async throws -> Account? {
        try await writer.read { db in
            try Row.fetchOne(db, sql: "SELECT * FROM accounts WHERE id = ?", arguments: [id.rawValue]).map(Self.account(from:))
        }
    }

    /// Deletes the account and everything that belongs to it (mail, bodies, drafts, journal...) in one transaction,
    /// then unlinks the cached blob files.
    public func removeAccount(id: AccountID) async throws {
        try await writer.write { db in
            try db.execute(sql: "DELETE FROM accounts WHERE id = ?", arguments: [id.rawValue])
        }
        try await purgeBlobTrash()
    }

    static func account(from row: Row) -> Account {
        Account(
            id: AccountID(row["id"] as String),
            email: row["email"],
            name: row["name"],
            provider: AccountProvider(rawValue: row["provider"]) ?? .gmailAppPassword,
            position: row["position"],
            createdAt: date(row["created_at"])
        )
    }

    static func requireAccount(_ db: Database, _ id: AccountID) throws {
        let exists = try Bool.fetchOne(db, sql: "SELECT EXISTS (SELECT 1 FROM accounts WHERE id = ?)", arguments: [id.rawValue]) ?? false
        guard exists else { throw StoreError.accountNotFound(id) }
    }

    // MARK: Mailbox sync state

    public func setMailboxSyncState(_ state: MailboxSyncState) async throws {
        try await writer.write { db in
            try Self.requireAccount(db, state.accountID)
            try db.execute(
                sql: """
                INSERT INTO mailbox_sync_state (account_id, mailbox, uidvalidity, uidnext, highestmodseq, backfill_low_uid, updated_at)
                VALUES (?, ?, ?, ?, ?, ?, ?)
                ON CONFLICT(account_id, mailbox) DO UPDATE SET uidvalidity = excluded.uidvalidity, uidnext = excluded.uidnext,
                    highestmodseq = excluded.highestmodseq, backfill_low_uid = excluded.backfill_low_uid, updated_at = excluded.updated_at
                """,
                arguments: [
                    state.accountID.rawValue, state.mailbox, state.uidValidity.map { Int64($0) }, state.uidNext.map { Int64($0) },
                    state.highestModSeq.map { Int64(bitPattern: $0) }, state.backfillLowUID.map { Int64($0) }, Self.ms(state.updatedAt),
                ]
            )
        }
    }

    public func mailboxSyncState(accountID: AccountID, mailbox: String) async throws -> MailboxSyncState? {
        try await writer.read { db in
            try Row.fetchOne(
                db,
                sql: "SELECT * FROM mailbox_sync_state WHERE account_id = ? AND mailbox = ?",
                arguments: [accountID.rawValue, mailbox]
            ).map { Self.mailboxSyncState(from: $0, accountID: accountID) }
        }
    }

    public func mailboxSyncStates(accountID: AccountID) async throws -> [MailboxSyncState] {
        try await writer.read { db in
            try Row.fetchAll(db, sql: "SELECT * FROM mailbox_sync_state WHERE account_id = ? ORDER BY mailbox", arguments: [accountID.rawValue])
                .map { Self.mailboxSyncState(from: $0, accountID: accountID) }
        }
    }

    /// Forgets a mailbox's cursor (UIDVALIDITY changed: the mailbox is synced again from scratch).
    public func removeMailboxSyncState(accountID: AccountID, mailbox: String) async throws {
        try await writer.write { db in
            try db.execute(sql: "DELETE FROM mailbox_sync_state WHERE account_id = ? AND mailbox = ?", arguments: [accountID.rawValue, mailbox])
        }
    }

    private static func mailboxSyncState(from row: Row, accountID: AccountID) -> MailboxSyncState {
        let validity: Int64? = row["uidvalidity"]
        let next: Int64? = row["uidnext"]
        let modseq: Int64? = row["highestmodseq"]
        let low: Int64? = row["backfill_low_uid"]
        return MailboxSyncState(
            accountID: accountID,
            mailbox: row["mailbox"],
            uidValidity: validity.map { UInt32(truncatingIfNeeded: $0) },
            uidNext: next.map { UInt32(truncatingIfNeeded: $0) },
            highestModSeq: modseq.map { UInt64(bitPattern: $0) },
            backfillLowUID: low.map { UInt32(truncatingIfNeeded: $0) },
            updatedAt: date(row["updated_at"])
        )
    }

    // MARK: Labels

    /// Replaces the account's label list with `labels` (what the IMAP LIST returned: system roles plus user labels by name).
    public func replaceLabels(accountID: AccountID, labels: [Label]) async throws {
        try await writer.write { db in
            try Self.requireAccount(db, accountID)
            try db.execute(sql: "DELETE FROM labels WHERE account_id = ?", arguments: [accountID.rawValue])
            for label in labels {
                try db.execute(
                    sql: """
                    INSERT OR REPLACE INTO labels
                        (account_id, id, name, kind, system_role, color_background, color_text, list_visibility, message_list_visibility)
                    VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)
                    """,
                    arguments: [
                        accountID.rawValue, label.id, label.name, label.kind.rawValue,
                        label.kind == .system ? Self.systemRole(forLabelID: label.id) : nil, label.colorBackground, label.colorText,
                        label.listVisibility.rawValue, label.messageListVisibility.rawValue,
                    ]
                )
            }
        }
    }

    /// The IMAP special-use role of a system label id (`nil` for ids that have none, such as UNREAD).
    static func systemRole(forLabelID id: String) -> String? {
        switch id {
        case SystemLabel.inbox: "inbox"
        case SystemLabel.sent: "sent"
        case SystemLabel.draft: "drafts"
        case SystemLabel.trash: "trash"
        case SystemLabel.spam: "spam"
        case SystemLabel.starred: "starred"
        case SystemLabel.important: "important"
        case "ALL": "all"
        default: nil
        }
    }

    public func labels(accountID: AccountID) async throws -> [Label] {
        try await writer.read { db in
            try Row.fetchAll(db, sql: "SELECT * FROM labels WHERE account_id = ? ORDER BY kind DESC, name COLLATE NOCASE", arguments: [accountID.rawValue])
                .map { row in
                    Label(
                        id: row["id"],
                        accountID: accountID,
                        name: row["name"],
                        kind: Label.Kind(rawValue: row["kind"]) ?? .user,
                        colorBackground: row["color_background"],
                        colorText: row["color_text"],
                        listVisibility: Label.ListVisibility(rawValue: row["list_visibility"]) ?? .show,
                        messageListVisibility: Label.MessageListVisibility(rawValue: row["message_list_visibility"]) ?? .show
                    )
                }
        }
    }
}
