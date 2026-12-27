import Foundation
import GNCore
import UserNotifications

/// The `userInfo` of a mail notification: account, mailbox and thread, nothing else.
public struct NotificationPayload: Hashable, Sendable {
    public var accountID: AccountID
    public var mailbox: String
    public var threadID: String

    public init(accountID: AccountID, mailbox: String, threadID: String) {
        self.accountID = accountID
        self.mailbox = mailbox
        self.threadID = threadID
    }

    public init?(userInfo: [AnyHashable: Any]) {
        guard let account = userInfo["accountId"] as? String, !account.isEmpty,
              let mailbox = userInfo["mailbox"] as? String, let thread = userInfo["threadId"] as? String, !thread.isEmpty else { return nil }
        self.init(accountID: AccountID(account), mailbox: mailbox, threadID: thread)
    }

    public var userInfo: [String: String] {
        ["accountId": accountID.rawValue, "mailbox": mailbox, "threadId": threadID]
    }

    public var intent: NavigationIntent {
        NavigationIntent(account: accountID, mailbox: MailboxLabels.selection(forLabel: mailbox, account: accountID), thread: threadID)
    }
}

public enum NotificationAction {
    public static let archive = "gn.notification.archive"
    public static let trash = "gn.notification.trash"
    public static let markRead = "gn.notification.mark-read"
    public static let copyCode = "gn.notification.copy-code"
    public static let newMail = "gn.notification.category.mail"
    public static let loginCode = "gn.notification.category.code"
}

public struct MailNotification: Sendable, Equatable {
    public var id: String
    public var title: String
    public var body: String
    public var payload: NotificationPayload
    /// Carries a sign-in code: the notification offers "Copy Code".
    public var hasCode: Bool
    /// The system plays the new-mail sound with this notification.
    public var playsSound = true

    public var category: String { hasCode ? NotificationAction.loginCode : NotificationAction.newMail }
}

/// What the services need from `UNUserNotificationCenter`; tests use a fake.
public protocol NotificationCenterClient: Sendable {
    func post(_ notification: MailNotification) async
    func remove(ids: [String]) async
}

public protocol Pasteboarding: Sendable {
    func copy(_ text: String) async
}

/// The real centre. Created lazily: `UNUserNotificationCenter.current()` needs an app bundle.
public struct SystemNotificationCenter: NotificationCenterClient {
    public init() {}

    /// Registers the banner action / Archive / Trash / Copy Code actions: the Banner Action from Settings comes first.
    public static func registerCategories(banner: BannerAction = .archive) {
        let center = UNUserNotificationCenter.current()
        let archive = UNNotificationAction(identifier: NotificationAction.archive, title: "Archive", options: [])
        let trash = UNNotificationAction(identifier: NotificationAction.trash, title: "Trash", options: [.destructive])
        let markRead = UNNotificationAction(identifier: NotificationAction.markRead, title: "Mark as Read", options: [])
        let copy = UNNotificationAction(identifier: NotificationAction.copyCode, title: "Copy Code", options: [])
        let primary = switch banner {
        case .archive: archive
        case .trash: trash
        case .markRead: markRead
        }
        let rest = [archive, trash].filter { $0.identifier != primary.identifier }
        center.setNotificationCategories([
            UNNotificationCategory(identifier: NotificationAction.newMail, actions: [primary] + rest, intentIdentifiers: [], options: []),
            UNNotificationCategory(identifier: NotificationAction.loginCode, actions: [copy, primary] + rest, intentIdentifiers: [], options: []),
        ])
    }

    /// Registers the actions and asks for permission.
    /// `true` when the user allows alerts (also when they did before).
    @discardableResult
    public func prepare(banner: BannerAction = .archive) async -> Bool {
        let center = UNUserNotificationCenter.current()
        Self.registerCategories(banner: banner)
        return (try? await center.requestAuthorization(options: [.alert, .badge, .sound])) ?? false
    }

    public func post(_ notification: MailNotification) async {
        let content = UNMutableNotificationContent()
        content.title = notification.title
        content.body = notification.body
        content.categoryIdentifier = notification.category
        content.userInfo = notification.payload.userInfo
        // One group per account, so two accounts never merge into one stack.
        content.threadIdentifier = notification.payload.accountID.rawValue
        if notification.playsSound { content.sound = UNNotificationSound(named: UNNotificationSoundName("copera-mail.caf")) }
        try? await UNUserNotificationCenter.current().add(UNNotificationRequest(identifier: notification.id, content: content, trigger: nil))
    }

    public func remove(ids: [String]) async {
        let center = UNUserNotificationCenter.current()
        center.removeDeliveredNotifications(withIdentifiers: ids)
        center.removePendingNotificationRequests(withIdentifiers: ids)
    }
}

public struct NoNotifications: NotificationCenterClient {
    public init() {}
    public func post(_ notification: MailNotification) async {}
    public func remove(ids: [String]) async {}
}

/// Maps Gmail label ids to the sidebar selection and back.
public enum MailboxLabels {
    public static func labelID(of mailbox: SystemMailbox) -> String? {
        switch mailbox {
        case .inbox: SystemLabel.inbox
        case .starred: SystemLabel.starred
        case .sent: SystemLabel.sent
        case .drafts: SystemLabel.draft
        case .spam: SystemLabel.spam
        case .trash: SystemLabel.trash
        case .allMail, .snoozed: nil
        }
    }

    public static func selection(forLabel id: String, account: AccountID) -> MailboxSelection {
        if let system = SystemMailbox.allCases.first(where: { labelID(of: $0) == id }) { return .system(system) }
        return .label(account, id)
    }
}
