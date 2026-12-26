import Foundation
@testable import GNAppCore
import GNCore
import GNStore
@testable import GNSync
import Synchronization

actor FakeNotifications: NotificationCenterClient {
    private(set) var posted: [MailNotification] = []
    private(set) var removed: [String] = []

    func post(_ notification: MailNotification) async { posted.append(notification) }
    func remove(ids: [String]) async { removed += ids }
}

actor FakeBadge: BadgeSink {
    private(set) var last: UnreadSummary?

    func update(_ summary: UnreadSummary) async { last = summary }
}

actor FakeColors: AccountColorAssigning {
    private(set) var colored: [AccountID] = []

    func assignColor(to account: AccountID) async { colored.append(account) }
    func removeColor(of account: AccountID) async { colored.removeAll { $0 == account } }
}

actor FakePasteboard: Pasteboarding {
    private(set) var copied: [String] = []

    func copy(_ text: String) async { copied.append(text) }
}

/// Records what the data source publishes.
actor UpdateLog {
    private(set) var updates: [DataSourceUpdate] = []

    init(_ stream: AsyncStream<DataSourceUpdate>) {
        Task { [weak self] in for await update in stream { await self?.append(update) } }
    }

    private func append(_ update: DataSourceUpdate) { updates.append(update) }

    func clear() async {
        try? await Task.sleep(for: .milliseconds(60))
        updates = []
    }

    func settled() async -> [DataSourceUpdate] {
        try? await Task.sleep(for: .milliseconds(120))
        return updates
    }
}

func eventually(timeout: Duration = .seconds(8), _ condition: @Sendable () async -> Bool) async -> Bool {
    let deadline = ContinuousClock.now + timeout
    while ContinuousClock.now < deadline {
        if await condition() { return true }
        try? await Task.sleep(for: .milliseconds(10))
    }
    return await condition()
}

/// An account connector that accepts any password (the real one talks to Gmail) and adds the account the way the app does.
struct AcceptingConnector: AccountConnector {
    let persist: LiveAccountConnector.Persist

    func verify(email: String, password: String) async throws(AccountConnectorError) {}

    func connect(email: String, password: String) async throws -> Account {
        try await persist(email, AppPasswordInput.normalized(password))
    }
}

/// AppServices over an in-memory store, in-memory credentials, one fake Gmail per address and fake system pieces. Fictitious data only.
final class Harness: Sendable {
    static let password = "abcdabcdabcdabcd"

    let store: MailStore
    let credentials = InMemoryAppPasswordCredentialStore()
    let notifications = FakeNotifications()
    let badge = FakeBadge()
    let colors = FakeColors()
    let pasteboard = FakePasteboard()
    let preferences: DomainPreferences
    let suite: String
    let gmails: [String: FakeGmail]
    let services: AppServices

    init(
        emails: [String] = ["alice@example.test", "bob@example.test"], store existing: MailStore? = nil,
        backgroundDownloads: Bool = false, configure: (inout AppServicesConfiguration) -> Void = { _ in }
    ) throws {
        store = try existing ?? MailStore.inMemory()
        let suite = "gnative-appcore-tests-\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite) ?? .standard
        defaults.removePersistentDomain(forName: suite)
        self.suite = suite
        preferences = DomainPreferences(defaults: defaults)
        let gmails = Dictionary(uniqueKeysWithValues: emails.map { ($0, FakeGmail(email: $0)) })
        self.gmails = gmails
        var configuration = AppServicesConfiguration(
            store: store, credentials: credentials, colors: colors,
            makeConnector: { AcceptingConnector(persist: $0) },
            makeServices: { account, _, config in
                // swiftlint:disable:next force_unwrapping
                let fake = gmails[account.email]!
                return AccountServices(server: fake, submitter: fake, config: config)
            }
        )
        configuration.preferences = preferences
        configuration.notificationCenter = notifications
        configuration.badge = badge
        configuration.pasteboard = pasteboard
        // The background prefetch is its own subject; the other suites look at lists and counts, so it is off unless asked for.
        configuration.syncConfig.prefetch.isEnabled = { backgroundDownloads }
        configuration.syncConfig.idleEnabled = false
        configure(&configuration)
        services = AppServices(configuration: configuration)
    }

    func gmail(_ email: String) -> FakeGmail {
        // swiftlint:disable:next force_unwrapping
        gmails[email]!
    }

    /// Adds the account and waits for its first sync to land its Inbox.
    @discardableResult
    func add(_ email: String, inbox count: Int = 0) async throws -> Account {
        let gmail = gmail(email)
        let prefix = String(email.unicodeScalars.first.map { Character($0) } ?? "x")
        // Oldest first, as Gmail assigns UIDs.
        for index in stride(from: count - 1, through: 0, by: -1) {
            gmail.addMessage(thread: String(0x500 + index, radix: 16), id: "\(prefix)\(index)", ageSeconds: Int64(index * 10))
        }
        let account = try await services.accountConnector().connect(email: email, password: Self.password)
        _ = await eventually { await self.services.sync(for: account.id) != nil }
        _ = await eventually { (try? await self.store.mailboxSyncState(accountID: account.id, mailbox: FakeGmail.allMail)) != nil }
        return account
    }
}
