import Foundation
import GNCore
import GNStore

/// "Send mail as" aliases. Gmail's IMAP cannot list the addresses a user verified under Settings > Accounts > Send mail as, so the
/// user enters them per account. A message sent from an alias carries it in `From:`; the SMTP envelope sender stays the account address
/// (Gmail authenticates that one and rewrites `From:` itself when the alias is not verified).
extension AppServices {
    /// The account's alias addresses in the order the user entered them. The account's own address is not included.
    public func aliases(account: AccountID) async -> [EmailAddress] {
        (try? await store.aliases(accountID: account)) ?? []
    }

    /// Replaces the account's aliases. Entries are trimmed; blank ones, repeats and the account's own address are dropped; an entry that
    /// is not an email address (no single "@", text on both sides, no spaces) throws `AppServicesError.invalidAlias` and nothing is saved.
    public func setAliases(_ aliases: [EmailAddress], account: AccountID) async throws {
        guard let record = try await store.account(id: account) else { throw AppServicesError.unknownAccount }
        var cleaned: [EmailAddress] = []
        for alias in aliases {
            let address = alias.email.trimmingCharacters(in: .whitespacesAndNewlines)
            if address.isEmpty { continue }
            guard Self.isPlausibleAddress(address) else { throw AppServicesError.invalidAlias }
            if address.caseInsensitiveCompare(record.email) == .orderedSame { continue }
            let name = alias.name?.trimmingCharacters(in: .whitespacesAndNewlines)
            cleaned.append(EmailAddress(name: name?.isEmpty == false ? name : nil, email: address))
        }
        try await store.setAliases(accountID: account, aliases: cleaned)
        hub.publish([account])
    }

    static func isPlausibleAddress(_ address: String) -> Bool {
        let parts = address.split(separator: "@", omittingEmptySubsequences: false)
        guard parts.count == 2, !parts[0].isEmpty, parts[1].contains("."), !parts[1].hasPrefix("."), !parts[1].hasSuffix(".") else { return false }
        return !address.contains(where: { $0.isWhitespace || $0 == "<" || $0 == ">" || $0 == "," })
    }

    /// The `From:` a message may carry: the account's address or one of its aliases (compared without case); anything else becomes the
    /// account's own address, so a stale composer choice never sends from an address Gmail would refuse.
    func allowedSender(_ requested: EmailAddress, account: AccountID) async -> EmailAddress {
        guard let record = try? await store.account(id: account) else { return requested }
        if requested.email.caseInsensitiveCompare(record.email) == .orderedSame { return requested }
        if let alias = await aliases(account: account).first(where: { $0.email.caseInsensitiveCompare(requested.email) == .orderedSame }) {
            return EmailAddress(name: requested.name ?? alias.name, email: alias.email)
        }
        return EmailAddress(name: requested.name, email: record.email)
    }
}
