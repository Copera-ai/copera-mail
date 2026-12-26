import Foundation
import GNCore
import GRDB

/// Contacts are addresses harvested from message headers: email, name, last time seen and how many times.
extension MailStore {
    // MARK: Writing

    /// Counts each address once more (people who wrote to the account, or were written to). The newest non-empty name wins.
    public func harvestContacts(accountID: AccountID, addresses: [EmailAddress], seenAt date: Date = Date()) async throws {
        try await writer.write { db in
            try Self.requireAccount(db, accountID)
            var tally: [String: (address: EmailAddress, count: Int)] = [:]
            for address in addresses where !address.email.isEmpty {
                let key = address.email.lowercased()
                let previous = tally[key]
                tally[key] = (address.name == nil ? (previous?.address ?? address) : address, (previous?.count ?? 0) + 1)
            }
            try Self.addContacts(db, accountID: accountID, tally: tally, seenAt: Self.ms(date))
        }
    }

    /// Counts people the user wrote to (recipients of sent messages): each call adds one to each address.
    public func recordSentRecipients(accountID: AccountID, recipients: [EmailAddress], at date: Date = Date()) async throws {
        try await harvestContacts(accountID: accountID, addresses: recipients, seenAt: date)
    }

    static func addContacts(_ db: Database, accountID: AccountID, tally: [String: (address: EmailAddress, count: Int)], seenAt: Int64) throws {
        let statement = try db.cachedStatement(sql: """
        INSERT INTO contacts (account_id, email, name, last_seen, count) VALUES (?, ?, ?, ?, ?)
        ON CONFLICT(account_id, email) DO UPDATE SET count = count + excluded.count,
            name = COALESCE(excluded.name, name), last_seen = MAX(last_seen, excluded.last_seen)
        """)
        for (email, entry) in tally {
            let name = entry.address.name.flatMap { $0.isEmpty ? nil : $0 }
            try statement.execute(arguments: [accountID.rawValue, email, name, seenAt, entry.count])
        }
    }

    public func block(email: String, accountID: AccountID) async throws {
        try await writer.write { db in
            try Self.requireAccount(db, accountID)
            try db.execute(sql: "INSERT OR IGNORE INTO contact_blocklist (account_id, email) VALUES (?, ?)", arguments: [accountID.rawValue, email])
        }
    }

    public func unblock(email: String, accountID: AccountID) async throws {
        try await writer.write { db in
            try db.execute(sql: "DELETE FROM contact_blocklist WHERE account_id = ? AND email = ?", arguments: [accountID.rawValue, email])
        }
    }

    // MARK: Suggestions

    /// Autocomplete: every word typed must be the beginning of a word of the name or of the address (or the
    /// address as a whole). Ranked by how often and how recently the address was seen, then by name.
    public func suggestions(accountID: AccountID, prefix: String, limit: Int = 8) async throws -> [ContactSuggestion] {
        let words = prefix.lowercased().split(whereSeparator: { $0.isWhitespace }).map(String.init)
        guard !words.isEmpty, limit > 0 else { return [] }
        return try await writer.read { db in
            try Self.rankSuggestions(db, accountID: accountID, words: words, limit: limit)
        }
    }

    private struct Candidate {
        var email: String
        var name: String?
        var count: Int64
        var lastSeen: Int64

        func matches(_ words: [String]) -> Bool {
            let local = email.split(separator: "@").first.map(String.init) ?? ""
            let haystack = ([name ?? "", email, local])
                .flatMap { $0.lowercased().split(whereSeparator: { !($0.isLetter || $0.isNumber) }).map(String.init) }
            let domain = email.split(separator: "@").dropFirst().first.map { $0.lowercased() } ?? ""
            return words.allSatisfy { word in
                email.lowercased().hasPrefix(word) || domain.hasPrefix(word) || haystack.contains { $0.hasPrefix(word) }
            }
        }
    }

    private static func rankSuggestions(_ db: Database, accountID: AccountID, words: [String], limit: Int) throws -> [ContactSuggestion] {
        let blockedRows = try String.fetchAll(db, sql: "SELECT email FROM contact_blocklist WHERE account_id = ?", arguments: [accountID.rawValue])
        let blocked = Set(blockedRows.map { $0.lowercased() })
        let like = "%" + (words.map { $0.replacingOccurrences(of: "%", with: "").replacingOccurrences(of: "_", with: "") }.first ?? "") + "%"
        let rows = try Row.fetchAll(
            db,
            sql: "SELECT email, name, count, last_seen FROM contacts WHERE account_id = ?1 AND (email LIKE ?2 OR name LIKE ?2) LIMIT 2000",
            arguments: [accountID.rawValue, like]
        )
        let candidates = rows.map { Candidate(email: $0["email"], name: $0["name"], count: $0["count"], lastSeen: $0["last_seen"]) }
        let ranked = candidates.filter { !blocked.contains($0.email.lowercased()) && $0.matches(words) }.sorted { lhs, rhs in
            if lhs.count != rhs.count { return lhs.count > rhs.count }
            if lhs.lastSeen != rhs.lastSeen { return lhs.lastSeen > rhs.lastSeen }
            let (lname, rname) = ((lhs.name ?? "").lowercased(), (rhs.name ?? "").lowercased())
            return lname != rname ? lname < rname : lhs.email.lowercased() < rhs.email.lowercased()
        }
        return ranked.prefix(limit).map { candidate in
            let score = (min(candidate.count, 1 << 20) << 40) | (max(candidate.lastSeen, 0) / 1000 << 8)
            return ContactSuggestion(name: candidate.name, email: candidate.email.lowercased(), score: score)
        }
    }
}
