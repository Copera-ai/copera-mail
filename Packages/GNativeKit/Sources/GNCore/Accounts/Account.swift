import Foundation

/// How an account reaches its mail. Only Gmail over IMAP/SMTP with an app password for now.
public enum AccountProvider: String, Sendable, Codable, Hashable {
    case gmailAppPassword = "gmail_app_password"
}

public struct Account: Hashable, Sendable, Codable, Identifiable {
    public var id: AccountID
    public var email: String
    public var name: String
    public var provider: AccountProvider
    /// Order in the account bar.
    public var position: Int
    public var createdAt: Date

    public init(
        id: AccountID = .generate(),
        email: String,
        name: String,
        provider: AccountProvider = .gmailAppPassword,
        position: Int = 0,
        createdAt: Date = Date()
    ) {
        self.id = id
        self.email = email
        self.name = name
        self.provider = provider
        self.position = position
        self.createdAt = createdAt
    }
}

/// Per-mailbox IMAP sync cursor. `mailbox` is the IMAP name (for example `INBOX` or `[Gmail]/All Mail`).
public struct MailboxSyncState: Hashable, Sendable, Codable {
    public var accountID: AccountID
    public var mailbox: String
    public var uidValidity: UInt32?
    public var uidNext: UInt32?
    public var highestModSeq: UInt64?
    /// Lowest UID whose header the backfill has stored; `nil` before the first batch, `1` (or below) when done.
    public var backfillLowUID: UInt32?
    public var updatedAt: Date

    public init(
        accountID: AccountID,
        mailbox: String,
        uidValidity: UInt32? = nil,
        uidNext: UInt32? = nil,
        highestModSeq: UInt64? = nil,
        backfillLowUID: UInt32? = nil,
        updatedAt: Date = Date()
    ) {
        self.accountID = accountID
        self.mailbox = mailbox
        self.uidValidity = uidValidity
        self.uidNext = uidNext
        self.highestModSeq = highestModSeq
        self.backfillLowUID = backfillLowUID
        self.updatedAt = updatedAt
    }
}
