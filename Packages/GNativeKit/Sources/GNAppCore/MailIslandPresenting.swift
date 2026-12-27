import Foundation
import GNCore

/// A new message as the notch island shows it: who it is for, who wrote it and what it says. Nothing else leaves the services.
public struct MailIslandItem: Sendable, Equatable {
    public var accountID: AccountID
    public var mailbox: String
    public var threadID: String
    public var messageID: String
    public var sender: String
    public var subject: String
    public var snippet: String
    /// The island itself plays the new-mail sound (notch-only delivery, sound on); with Notification Center the system plays it.
    public var playsSound: Bool

    public init(
        accountID: AccountID, mailbox: String, threadID: String, messageID: String, sender: String, subject: String, snippet: String,
        playsSound: Bool
    ) {
        self.accountID = accountID
        self.mailbox = mailbox
        self.threadID = threadID
        self.messageID = messageID
        self.sender = sender
        self.subject = subject
        self.snippet = snippet
        self.playsSound = playsSound
    }

    /// Where a click goes: that account's thread, by stable id.
    public var payload: NotificationPayload { NotificationPayload(accountID: accountID, mailbox: mailbox, threadID: threadID) }
}

/// What the services need from the notch island; the app draws it, tests use a fake so GNAppCore stays UI-free.
public protocol MailIslandPresenting: Sendable {
    func present(_ item: MailIslandItem) async
}

public struct NoMailIsland: MailIslandPresenting {
    public init() {}
    public func present(_ item: MailIslandItem) async {}
}
