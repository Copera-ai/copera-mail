import Foundation
import GNCore
import GRDB

/// A user label renamed: `from` and `to` are the full IMAP names, which are also the label ids.
public struct LabelRename: Hashable, Sendable {
    public var from: String
    public var to: String

    public init(from: String, to: String) {
        self.from = from
        self.to = to
    }
}

/// Local effects of creating, renaming and deleting user labels (after Gmail accepted the change). A user label's id is its full IMAP
/// name ("Work/Reports"), so a rename rewrites the id everywhere it is stored.
extension MailStore {
    /// Adds the user label to the account's list (it has no messages yet).
    public func addLabel(accountID: AccountID, name: String) async throws {
        try await writer.write { db in
            try Self.requireAccount(db, accountID)
            try db.execute(
                sql: "INSERT OR IGNORE INTO labels (account_id, id, name, kind) VALUES (?, ?, ?, 'user')",
                arguments: [accountID.rawValue, name, name]
            )
        }
    }

    /// Renames user labels in one transaction: the label rows, the message links and the per-thread counters. The renames are applied
    /// in the order given (a parent and its children are independent names). Returns the ids of the threads that carry any of them.
    @discardableResult
    public func renameLabels(accountID: AccountID, renames: [LabelRename]) async throws -> [String] {
        try await writer.write { db in
            let account = accountID.rawValue
            var threads = Set<String>()
            for rename in renames where rename.from != rename.to {
                threads.formUnion(try Self.threadIDs(db, account: account, label: rename.from))
                try db.execute(sql: "DELETE FROM labels WHERE account_id = ? AND id = ? AND ? != ?", arguments: [account, rename.to, rename.to, rename.from])
                try db.execute(
                    sql: "UPDATE labels SET id = ?, name = ? WHERE account_id = ? AND id = ? AND kind = 'user'",
                    arguments: [rename.to, rename.to, account, rename.from]
                )
                try db.execute(
                    sql: "UPDATE OR REPLACE message_labels SET label_id = ? WHERE account_id = ? AND label_id = ?",
                    arguments: [rename.to, account, rename.from]
                )
                try db.execute(
                    sql: "UPDATE OR REPLACE thread_labels SET label_id = ? WHERE account_id = ? AND label_id = ?",
                    arguments: [rename.to, account, rename.from]
                )
            }
            return threads.sorted()
        }
    }

    /// Deletes the user label: its row and its links to messages and threads (the messages stay). Returns the ids of the threads that had it.
    @discardableResult
    public func removeLabel(accountID: AccountID, id: String) async throws -> [String] {
        try await writer.write { db in
            let account = accountID.rawValue
            let threads = try Self.threadIDs(db, account: account, label: id)
            try db.execute(sql: "DELETE FROM labels WHERE account_id = ? AND id = ? AND kind = 'user'", arguments: [account, id])
            try db.execute(sql: "DELETE FROM message_labels WHERE account_id = ? AND label_id = ?", arguments: [account, id])
            try db.execute(sql: "DELETE FROM thread_labels WHERE account_id = ? AND label_id = ?", arguments: [account, id])
            return threads.sorted()
        }
    }

    private static func threadIDs(_ db: Database, account: String, label: String) throws -> [String] {
        try String.fetchAll(
            db,
            sql: "SELECT t.id FROM thread_labels tl JOIN threads t ON t.pk = tl.thread_pk WHERE tl.account_id = ? AND tl.label_id = ?",
            arguments: [account, label]
        )
    }

    // MARK: Send-as aliases

    /// The account's "Send mail as" addresses, in the order the user entered them (the account's own address is not among them).
    public func aliases(accountID: AccountID) async throws -> [EmailAddress] {
        try await writer.read { db in
            try Row.fetchAll(
                db, sql: "SELECT address, name FROM account_aliases WHERE account_id = ? ORDER BY position", arguments: [accountID.rawValue]
            ).map { EmailAddress(name: $0["name"], email: $0["address"]) }
        }
    }

    /// Replaces the account's alias list. Blank and repeated addresses are dropped (addresses compare case-insensitively).
    public func setAliases(accountID: AccountID, aliases: [EmailAddress]) async throws {
        try await writer.write { db in
            try Self.requireAccount(db, accountID)
            try db.execute(sql: "DELETE FROM account_aliases WHERE account_id = ?", arguments: [accountID.rawValue])
            var seen = Set<String>()
            for alias in aliases {
                let address = alias.email.trimmingCharacters(in: .whitespacesAndNewlines)
                guard !address.isEmpty, seen.insert(address.lowercased()).inserted else { continue }
                let name = alias.name?.trimmingCharacters(in: .whitespacesAndNewlines)
                try db.execute(
                    sql: "INSERT INTO account_aliases (account_id, address, name, position) VALUES (?, ?, ?, ?)",
                    arguments: [accountID.rawValue, address, name?.isEmpty == false ? name : nil, seen.count]
                )
            }
        }
    }
}
