import Foundation

// Every enum is a String (or Int) raw value: stored JSON stays readable, and a value a newer build wrote that this build does not know
// is dropped by the tolerant decoder (the field falls back to its default) instead of failing the whole panel.

public enum AppTheme: String, Codable, CaseIterable, Sendable { case system, light, dark }

/// The row height of the message list.
public enum ListDensity: String, Codable, CaseIterable, Sendable { case dense, compact, standard, expanded }

public enum SwipeKind: String, Codable, CaseIterable, Sendable { case markUnread, star, archive, trash }

public enum NextSelection: String, Codable, CaseIterable, Sendable {
    case rowBelow, rowAbove, none

    /// The help sentence under the "Next Selection" popup.
    public var help: String {
        switch self {
        case .rowBelow: "After you archive or trash a conversation, the row below it is selected."
        case .rowAbove: "After you archive or trash a conversation, the row above it is selected."
        case .none: "After you archive or trash a conversation, nothing is selected."
        }
    }
}

public enum ConversationOrder: String, Codable, CaseIterable, Sendable { case oldestFirst, newestFirst }

public enum AttachmentOpener: String, Codable, CaseIterable, Sendable { case internalFolder, downloadsFolder }

/// Settings › Reading & Privacy › "Message appearance in Dark Mode". Automatic adapts mail to the dark theme; always light uses a paper card.
public enum MessageDarkMode: String, Codable, CaseIterable, Sendable { case automatic, alwaysLight }

public enum MarkReadPolicy: String, Codable, CaseIterable, Sendable { case immediately, afterDelay, manually, onlyInWindow }

public enum DeleteKeyAction: String, Codable, CaseIterable, Sendable {
    case promptForPreference, archiveRemovingCurrentLabel, archiveRemovingFromInbox, trash
}

public enum UpdateChannel: String, Codable, CaseIterable, Sendable { case stable, latest }

public enum ComposeFrom: String, Codable, CaseIterable, Sendable { case automatic, selectedAccount, fixed }

public enum ComposeFormat: String, Codable, CaseIterable, Sendable { case richText, plainText }

public enum DefaultFont: String, Codable, CaseIterable, Sendable { case sansSerif, serif, monospace, wide, narrow }

/// Seconds a sent message waits before it leaves. `disabled` sends at once.
public enum UndoSendDelay: Int, Codable, CaseIterable, Sendable {
    case disabled = 0, seconds5 = 5, seconds10 = 10, seconds20 = 20, seconds30 = 30

    public var seconds: Int { rawValue }
}

public enum SelectionQuoting: String, Codable, CaseIterable, Sendable { case askMe, entireMessage, selectedText }

public enum BannerAction: String, Codable, CaseIterable, Sendable {
    case archive, trash, markRead

    /// The primary button of a new-mail banner (the system notification and the notch island).
    public var title: String {
        switch self {
        case .archive: "Archive"
        case .trash: "Trash"
        case .markRead: "Mark as Read"
        }
    }

    public var symbol: String {
        switch self {
        case .archive: "archivebox"
        case .trash: "trash"
        case .markRead: "envelope.open"
        }
    }

    /// Shown for a moment once the action ran.
    public var confirmation: String {
        switch self {
        case .archive: "Archived"
        case .trash: "Moved to Trash"
        case .markRead: "Marked as read"
        }
    }
}

public enum NotificationSound: String, Codable, CaseIterable, Sendable { case standard, none }

/// Where a new-mail notification appears: the notch island, Notification Center, both, or nowhere. Global, with an optional override per inbox.
public enum NotificationDelivery: String, Codable, CaseIterable, Sendable {
    case notch, notchAndSystem, system, none

    public var settingsTitle: String {
        switch self {
        case .notch: "Notch only"
        case .notchAndSystem: "Notch and Notification Center"
        case .system: "Notification Center only"
        case .none: "None"
        }
    }

    public var showsInNotch: Bool { self == .notch || self == .notchAndSystem }
    public var showsInSystem: Bool { self == .system || self == .notchAndSystem }
}

/// How long the notch island or the pop-up card stays on screen (Settings › Notifications and General). The raw value is the seconds;
/// 0 keeps it until the user dismisses it.
public enum DisplayDuration: Int, Codable, CaseIterable, Sendable {
    case seconds5 = 5, seconds8 = 8, seconds10 = 10, seconds12 = 12, seconds15 = 15, seconds20 = 20, seconds30 = 30
    case untilDismissed = 0

    /// `nil` when it stays until dismissed.
    public var seconds: Int? { self == .untilDismissed ? nil : rawValue }

    public var settingsTitle: String {
        switch self {
        case .untilDismissed: "Until dismissed"
        default: "\(rawValue) seconds"
        }
    }
}

/// "Notify me about" of one account.
public enum NotifyScope: String, Codable, CaseIterable, Sendable { case all, inbox, important, none }

public enum ShortcutSet: String, Codable, CaseIterable, Sendable { case gnative, appleMail, gmail }

/// Which AI the user chose. `claudeCode` and `codex` run the user's own CLI; the others take a key kept in the Keychain.
/// Codex's service tier: Fast is quicker (and uses the plan faster), Standard is the CLI default.
public enum AISpeed: String, Codable, CaseIterable, Sendable { case standard, fast }

/// Reasoning effort for Codex and the Claude CLI. `default` passes nothing. The raw values are what both CLIs take.
public enum AIEffortChoice: String, Codable, CaseIterable, Sendable { case `default`, low, medium, high, xhigh, max }

public enum AIProvider: String, Codable, CaseIterable, Sendable { case anthropic, openai, google, localAgent, claudeCode, codex, openAICompatible }
