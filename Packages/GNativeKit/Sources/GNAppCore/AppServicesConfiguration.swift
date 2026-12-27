import AppKit
import Foundation
import GNCore
import GNDesign
import GNImap
import GNSmtp
import GNStore
import GNSync

/// Gives a new account its colour and takes it back when the account goes (the `AccountColorStore` of GNDesign in the app).
public protocol AccountColorAssigning: Sendable {
    func assignColor(to account: AccountID) async
    func removeColor(of account: AccountID) async
}

public struct DesignColorAssigner: AccountColorAssigning {
    private let store: AccountColorStore

    public init(store: AccountColorStore) {
        self.store = store
    }

    public func assignColor(to account: AccountID) async {
        await MainActor.run { _ = store.ensureTint(for: account.rawValue) }
    }

    public func removeColor(of account: AccountID) async {
        await MainActor.run { store.removeTint(for: account.rawValue) }
    }
}

public struct SystemPasteboard: Pasteboarding {
    public init() {}

    public func copy(_ text: String) async {
        await MainActor.run {
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(text, forType: .string)
        }
    }
}

/// Everything `AppServices` touches outside itself, so tests replace each piece.
public struct AppServicesConfiguration: Sendable {
    public var store: MailStore
    /// Where the app passwords live (the Keychain in the app).
    public var credentials: any AppPasswordCredentialStoring
    /// The connector that verifies an app password and, through `persist`, adds the account.
    public var makeConnector: @Sendable (_ persist: @escaping LiveAccountConnector.Persist) -> any AccountConnector
    /// Builds the IMAP and SMTP sides of an account from its app password.
    public var makeServices: @Sendable (_ account: Account, _ password: String, _ config: SyncConfig) -> AccountServices
    public var colors: any AccountColorAssigning
    public var preferences: DomainPreferences
    public var notificationCenter: any NotificationCenterClient
    public var pasteboard: any Pasteboarding
    /// Where "Notch" deliveries of new mail are shown (the island in the app).
    public var mailIsland: any MailIslandPresenting
    public var badge: any BadgeSink
    public var syncConfig: SyncConfig
    public var clock: SyncClock
    /// Follow network and wake notifications (reconnect, sync now). On in the app, off in tests.
    public var monitorsSystem = false
    /// "Syncing…" in the footer is dropped when the account has shown no sign of life (a status or a count) for this long, whatever the
    /// engine says: a stuck cycle can never keep the footer on for good.
    public var syncStaleAfter: TimeInterval = 180

    public init(
        store: MailStore,
        credentials: any AppPasswordCredentialStoring,
        colors: any AccountColorAssigning,
        makeConnector: @escaping @Sendable (@escaping LiveAccountConnector.Persist) -> any AccountConnector = { LiveAccountConnector(persist: $0) },
        makeServices: @escaping @Sendable (Account, String, SyncConfig) -> AccountServices = AppServicesConfiguration.liveServices
    ) {
        self.store = store
        self.credentials = credentials
        self.colors = colors
        self.makeConnector = makeConnector
        self.makeServices = makeServices
        preferences = DomainPreferences()
        notificationCenter = NoNotifications()
        pasteboard = SystemPasteboard()
        mailIsland = NoMailIsland()
        badge = NoBadge()
        syncConfig = SyncConfig()
        clock = .system
    }

    /// Gmail over IMAP (imap.gmail.com:993, one command and one IDLE connection) and SMTP (smtp.gmail.com:465).
    public static func liveServices(account: Account, password: String, config: SyncConfig) -> AccountServices {
        let pool = IMAPConnectionPool(user: account.email, password: password)
        let smtp = SMTPClient(configuration: SMTPClient.Configuration(username: account.email, password: password))
        return AccountServices(server: LiveGmailServer(pool: pool), submitter: LiveMailSubmitter(client: smtp), config: config)
    }

    /// The production setup: the default database, the login Keychain, the real notification centre and the Dock badge.
    @MainActor
    public static func live(colors: AccountColorStore) throws -> AppServicesConfiguration {
        var configuration = AppServicesConfiguration(
            store: try MailStore.open(), credentials: AppPasswordCredentialStore(), colors: DesignColorAssigner(store: colors)
        )
        configuration.notificationCenter = SystemNotificationCenter()
        configuration.badge = DockBadgeSink()
        configuration.monitorsSystem = true
        let domain = configuration.preferences
        configuration.syncConfig.prefetch.isEnabled = { domain.downloadInBackground }
        configuration.syncConfig.prefetch.environmentAllows = { PowerConditions.allowsBackgroundWork() }
        // Bodies and attachments the prefetch stores stop at 2 GiB of cache; the user's own opens are never refused.
        configuration.syncConfig.prefetch.cacheLimitBytes = 2 * 1_024 * 1_024 * 1_024
        return configuration
    }
}
