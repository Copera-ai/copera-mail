import Foundation
import GNCore
import GNMime
import GNSearch
import GNStore
import GNSync
import Synchronization

public enum AppServicesError: Error, Equatable {
    case unknownAccount
    case invalidOrder
    /// A "Send mail as" entry that is not an email address.
    case invalidAlias
}

/// Fans data source updates out to every subscriber. An update names the accounts whose data moved, nothing else.
///
/// Updates are coalesced: the first one goes out at once, and the ones that follow within `interval` leave together as a single update
/// naming the union of their accounts. A page download publishes dozens of events (progress, threads, status); each used to rebuild the
/// window's counters and list, so the main thread never caught up.
final class UpdateHub: Sendable {
    private struct Pending {
        var accounts: Set<AccountID> = []
        var lastFlush: ContinuousClock.Instant?
        var scheduled = false
    }

    private let continuations = Mutex<[UUID: AsyncStream<DataSourceUpdate>.Continuation]>([:])
    private let pending = Mutex(Pending())
    private let interval: Duration

    init(interval: Duration = .milliseconds(80)) { self.interval = interval }

    func stream() -> AsyncStream<DataSourceUpdate> {
        AsyncStream { continuation in
            let id = UUID()
            continuations.withLock { $0[id] = continuation }
            continuation.onTermination = { [weak self] _ in
                self?.continuations.withLock { _ = $0.removeValue(forKey: id) }
            }
        }
    }

    func publish(_ accounts: Set<AccountID>) {
        guard !accounts.isEmpty else { return }
        let now = ContinuousClock.now
        let action: (flush: Set<AccountID>?, wait: Duration?) = pending.withLock { state in
            state.accounts.formUnion(accounts)
            if state.scheduled { return (nil, nil) }
            if let last = state.lastFlush, now - last < interval {
                state.scheduled = true
                return (nil, interval - (now - last))
            }
            state.lastFlush = now
            defer { state.accounts = [] }
            return (state.accounts, nil)
        }
        if let flush = action.flush { deliver(flush) }
        if let wait = action.wait {
            Task { [weak self] in
                try? await Task.sleep(for: wait)
                self?.flushScheduled()
            }
        }
    }

    private func flushScheduled() {
        let flush: Set<AccountID> = pending.withLock { state in
            state.scheduled = false
            state.lastFlush = .now
            defer { state.accounts = [] }
            return state.accounts
        }
        if !flush.isEmpty { deliver(flush) }
    }

    private func deliver(_ accounts: Set<AccountID>) {
        let targets = continuations.withLock { Array($0.values) }
        for continuation in targets { continuation.yield(DataSourceUpdate(changedAccounts: accounts)) }
    }
}

/// The layer between the domain and the UI: the store, the accounts, the sync coordinator, notifications and the badge.
/// Nothing here knows SwiftUI. Every thing it reports carries the account it belongs to.
public actor AppServices {
    public let configuration: AppServicesConfiguration
    let store: MailStore
    let coordinator: SyncCoordinator
    let hub = UpdateHub()
    let codeHub = LoginCodeHub()
    let arrivalHub = ArrivalHub()
    let sendHub = SendUpdateHub()
    let focusMute = FocusMute()
    let preferences: DomainPreferences

    private(set) var accounts: [Account] = []
    /// Accounts whose sync was started (they have an app password).
    var launched: Set<AccountID> = []
    var needsLogin: Set<AccountID> = []
    var statuses: [AccountID: AccountSyncStatus] = [:]
    var progress: [AccountID: (done: Int, total: Int)] = [:]
    /// When a download count last reached the UI: counts are published at most twice a second.
    var progressPublishedAt: [AccountID: Date] = [:]
    var lastSync: [AccountID: Date] = [:]
    /// When each account last showed it is working (a "syncing" status or a count); the footer ignores work older than `syncStaleAfter`.
    var syncActivity: [AccountID: Date] = [:]
    var syncWatchdogs: [AccountID: Task<Void, Never>] = [:]
    var delivered: [String: DeliveredNotification] = [:]
    var pump: Task<Void, Never>?

    public init(configuration: AppServicesConfiguration) {
        self.configuration = configuration
        store = configuration.store
        preferences = configuration.preferences
        coordinator = SyncCoordinator(store: configuration.store, clock: configuration.clock)
    }

    // MARK: Lifecycle

    /// Loads the accounts, finds their app passwords in the Keychain and starts syncing each. An account without a password
    /// is shown as "sign-in expired" and does not sync until `updateAppPassword`.
    public func start() async throws {
        startPump()
        if configuration.monitorsSystem { await coordinator.startMonitoringSystem() }
        accounts = preferences.ordered(try await store.accounts()) { $0.id }
        // Views that name an account that is gone (removed while the app was not looking) lose it.
        preferences.views.prune(keeping: accounts.map(\.id))
        for account in accounts { await launch(account) }
        await refreshBadge()
        hub.publish(Set(accounts.map(\.id)))
    }

    /// Stops every sync and push connection (app quit).
    public func shutdown() async {
        await coordinator.shutdown()
        pump?.cancel()
        pump = nil
    }

    /// The coordinator's view: every account offline, some syncing, some needing a login.
    public func globalState() async -> GlobalSyncState {
        await coordinator.state
    }

    public func sync(for id: AccountID) async -> AccountSync? {
        await coordinator.sync(for: id)
    }

    /// Runs a cycle on every account now (pull to refresh, network back).
    public func syncAll() async {
        await coordinator.syncAll()
    }

    /// The sync events of every account (dev tools print their kinds and counts, never their content).
    public nonisolated var syncEvents: AsyncStream<SyncEvent> { coordinator.events }

    public nonisolated var mailStore: MailStore { store }

    public func makeDataSource() -> LiveMainWindowDataSource {
        LiveMainWindowDataSource(services: self, store: store, hub: hub, preferences: preferences)
    }

    public func searchService() async -> SearchService {
        var remotes: [AccountID: any RemoteMessageSearching] = [:]
        for account in accounts {
            if let sync = await coordinator.sync(for: account.id) { remotes[account.id] = sync }
        }
        return SearchService(store: store, remotes: remotes)
    }

    func launch(_ account: Account) async {
        guard let password = try? configuration.credentials.load(forEmail: account.email) else {
            needsLogin.insert(account.id)
            return
        }
        await begin(account, password: password)
    }

    func begin(_ account: Account, password: String) async {
        startPump()
        needsLogin.remove(account.id)
        launched.insert(account.id)
        let services = configuration.makeServices(account, password, configuration.syncConfig)
        await coordinator.add(account, services: services)
    }

    // MARK: Accounts

    /// Rail order.
    public func orderedAccounts() -> [Account] { accounts }

    public func account(_ id: AccountID) -> Account? { accounts.first { $0.id == id } }

    /// The connector the onboarding and Settings use: it verifies an app password against Gmail and, on success, adds the account
    /// (saves the password in the Keychain, stores the account with a colour and starts its sync).
    public nonisolated func accountConnector() -> any AccountConnector {
        configuration.makeConnector { [weak self] email, password in
            guard let self else { throw AppServicesError.unknownAccount }
            return try await self.persist(email: email, password: password)
        }
    }

    /// Stores a verified account. An address that is already here reconnects that account instead of adding a second one.
    func persist(email: String, password: String) async throws -> Account {
        let key = AppPasswordInput.normalizedEmail(email)
        try configuration.credentials.save(password: password, forEmail: key)
        if let existing = accounts.first(where: { AppPasswordInput.normalizedEmail($0.email) == key }) {
            progress[existing.id] = nil
            statuses[existing.id] = nil
            await coordinator.remove(existing.id)
            await begin(existing, password: password)
            hub.publish([existing.id])
            return existing
        }
        let account = Account(email: key, name: Self.displayName(for: key), position: accounts.count)
        try await store.save(account: account)
        accounts.append(account)
        preferences.accountOrder = accounts.map(\.id)
        await configuration.colors.assignColor(to: account.id)
        await begin(account, password: password)
        hub.publish([account.id])
        return account
    }

    /// "Update app password": verifies the new password, stores it and restarts that account's sync. Throws `AccountConnectorError`.
    public func updateAppPassword(_ id: AccountID, password: String) async throws {
        guard let account = account(id) else { throw AppServicesError.unknownAccount }
        let connector = configuration.makeConnector { _, _ in account }
        try await connector.verify(email: account.email, password: AppPasswordInput.normalized(password))
        try configuration.credentials.save(password: password, forEmail: account.email)
        statuses[id] = nil
        progress[id] = nil
        await coordinator.remove(id)
        await begin(account, password: AppPasswordInput.normalized(password))
        hub.publish([id])
    }

    /// Stops the account and deletes its rows, its colour and its Keychain entry.
    public func removeAccount(_ id: AccountID) async throws {
        guard let account = account(id) else { throw AppServicesError.unknownAccount }
        await coordinator.remove(id, purge: true)
        try? configuration.credentials.delete(forEmail: account.email)
        await configuration.colors.removeColor(of: id)
        preferences.forgetNotificationSetting(for: id)
        accounts.removeAll { $0.id == id }
        preferences.accountOrder = accounts.map(\.id)
        // The account leaves every view; a view left with fewer than two accounts is deleted (the window falls back, see `MailSelectionModel.setViews`).
        preferences.views.prune(keeping: accounts.map(\.id))
        launched.remove(id)
        statuses[id] = nil
        progress[id] = nil
        lastSync[id] = nil
        needsLogin.remove(id)
        let gone = delivered.filter { $0.value.accountID == id }.map(\.key)
        for key in gone { delivered[key] = nil }
        await configuration.notificationCenter.remove(ids: gone)
        await refreshBadge()
        hub.publish([id])
    }

    /// Saves a new rail order. `ids` must be exactly the current accounts.
    public func reorder(_ ids: [AccountID]) async throws {
        guard Set(ids) == Set(accounts.map(\.id)), ids.count == accounts.count else { throw AppServicesError.invalidOrder }
        accounts = ids.compactMap { id in accounts.first { $0.id == id } }
        preferences.accountOrder = ids
        for (position, account) in accounts.enumerated() where account.position != position {
            var moved = account
            moved.position = position
            try await store.save(account: moved)
            accounts[position] = moved
        }
        hub.publish(Set(ids))
    }

    // MARK: Views

    /// The saved views, in rail order.
    public nonisolated var viewStore: AccountViewStore { preferences.views }

    public func views() -> [AccountView] { preferences.views.views }

    /// Saves a view of two or more accounts (`AccountViewError` when the name or the members are not valid).
    @discardableResult
    public func createView(name: String, accountIDs: [AccountID]) throws -> AccountView {
        let view = try preferences.views.create(name: name, accountIDs: accountIDs, railOrder: accounts.map(\.id))
        hub.publish(Set(view.accountIDs))
        return view
    }

    /// Renames a view and/or changes its members.
    @discardableResult
    public func updateView(_ id: AccountViewID, name: String, accountIDs: [AccountID]) throws -> AccountView {
        let old = preferences.views.view(id)
        let view = try preferences.views.update(id, name: name, accountIDs: accountIDs, railOrder: accounts.map(\.id))
        hub.publish(Set(view.accountIDs).union(old?.accountIDs ?? []))
        return view
    }

    public func deleteView(_ id: AccountViewID) {
        let old = preferences.views.view(id)
        if preferences.views.delete(id), let old { hub.publish(Set(old.accountIDs)) }
    }

    /// Moves a view to `index` among the views.
    public func moveView(_ id: AccountViewID, to index: Int) throws {
        try preferences.views.move(id, to: index)
    }

    /// Saves a new order of the views. `ids` must be exactly the existing views.
    public func reorderViews(_ ids: [AccountViewID]) throws {
        try preferences.views.reorder(ids)
    }

    /// The badge of each view circle: the sum of its members' inbox unread counts.
    public func viewUnread() async -> [AccountViewID: Int] {
        let rail = await railAccounts()
        return Dictionary(uniqueKeysWithValues: preferences.views.views.map { ($0.id, $0.unread(in: rail)) })
    }

    static func displayName(for email: String) -> String {
        let local = email.split(separator: "@").first.map(String.init) ?? email
        return local.prefix(1).uppercased() + local.dropFirst()
    }
}
