import Foundation
import GNCore
import GNStore

/// What the app shows about sync as a whole.
public struct GlobalSyncState: Sendable, Equatable {
    /// Every account is offline (and there is at least one).
    public var isOffline = false
    /// Some account is running a cycle.
    public var isSyncing = false
    /// Some account needs a new app password.
    public var needsLogin = false
}

/// What the coordinator needs to run an account: its IMAP and SMTP sides.
public struct AccountServices: Sendable {
    public var server: any GmailServer
    public var submitter: any MailSubmitting
    public var config: SyncConfig

    public init(server: any GmailServer, submitter: any MailSubmitting, config: SyncConfig = SyncConfig()) {
        self.server = server
        self.submitter = submitter
        self.config = config
    }
}

/// Creates and tears down the per-account sync actors, merges their events and keeps the global state.
public actor SyncCoordinator {
    public nonisolated let events: AsyncStream<SyncEvent>
    public nonisolated let globalStates: AsyncStream<GlobalSyncState>

    private let store: MailStore
    private let clock: SyncClock
    private let eventContinuation: AsyncStream<SyncEvent>.Continuation
    private let stateContinuation: AsyncStream<GlobalSyncState>.Continuation

    private struct Entry {
        var sync: AccountSync
        var task: Task<Void, Never>
    }

    private var entries: [AccountID: Entry] = [:]
    private var statuses: [AccountID: AccountSyncStatus] = [:]
    private var lastState = GlobalSyncState()
    private var systemTask: Task<Void, Never>?

    public init(store: MailStore, clock: SyncClock = .system) {
        self.store = store
        self.clock = clock
        (events, eventContinuation) = AsyncStream<SyncEvent>.makeStream(bufferingPolicy: .unbounded)
        (globalStates, stateContinuation) = AsyncStream<GlobalSyncState>.makeStream(bufferingPolicy: .bufferingNewest(1))
    }

    // MARK: Accounts

    public var accountIDs: [AccountID] { entries.keys.sorted() }
    public var state: GlobalSyncState { lastState }

    public func sync(for id: AccountID) -> AccountSync? { entries[id]?.sync }

    /// Starts syncing an account (replacing a running actor for the same id). The account must exist in the store.
    @discardableResult
    public func add(_ account: Account, services: AccountServices) async -> AccountSync {
        if entries[account.id] != nil { await remove(account.id) }
        let sync = AccountSync(
            accountID: account.id, server: services.server, submitter: services.submitter, store: store, config: services.config, clock: clock
        )
        let events = sync.events
        let task = Task { [weak self] in
            for await event in events { await self?.forward(event) }
        }
        entries[account.id] = Entry(sync: sync, task: task)
        statuses[account.id] = .idle(lastSync: nil)
        await sync.start()
        publishState()
        return sync
    }

    /// Stops an account: its loop and connections end, and (with `purge`) its rows leave the store.
    public func remove(_ id: AccountID, purge: Bool = false) async {
        guard let entry = entries.removeValue(forKey: id) else { return }
        statuses[id] = nil
        await entry.sync.stop()
        _ = await entry.task.value
        if purge { try? await store.removeAccount(id: id) }
        publishState()
    }

    /// Stops everything (app quit).
    public func shutdown() async {
        systemTask?.cancel()
        for id in accountIDs { await remove(id) }
        eventContinuation.finish()
        stateContinuation.finish()
    }

    // MARK: Triggers

    /// Runs a cycle on every account now.
    public func syncAll() async {
        for entry in entries.values { await entry.sync.wake() }
    }

    /// The network changed or the Mac woke: reconnect and sync.
    public func systemEvent(_ event: SystemEvent) async {
        for entry in entries.values { await entry.sync.reconnect() }
    }

    /// Follows network and sleep/wake notifications (`NWPathMonitor`, `NSWorkspace`).
    public func startMonitoringSystem() {
        guard systemTask == nil else { return }
        let stream = SystemEvents.stream()
        systemTask = Task { [weak self] in
            for await event in stream { await self?.systemEvent(event) }
        }
    }

    // MARK: Internals

    private func forward(_ event: SyncEvent) {
        if case let .status(status) = event.kind, entries[event.accountID] != nil {
            statuses[event.accountID] = status
            publishState()
        }
        eventContinuation.yield(event)
    }

    private func publishState() {
        var next = GlobalSyncState()
        let all = Array(statuses.values)
        next.isOffline = !all.isEmpty && all.allSatisfy { if case .offline = $0 { true } else { false } }
        next.isSyncing = all.contains { $0 == .syncing }
        next.needsLogin = all.contains { $0 == .loginExpired }
        guard next != lastState else { return }
        lastState = next
        stateContinuation.yield(next)
    }
}
