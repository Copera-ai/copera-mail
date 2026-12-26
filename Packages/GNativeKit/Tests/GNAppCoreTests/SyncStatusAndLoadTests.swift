import Foundation
@testable import GNAppCore
import GNCore
import GNStore
@testable import GNSync
import Testing

/// SW-73: the footer never keeps a stale "N of M", and a page load costs the window a handful of updates, not dozens.
@Suite(.serialized) struct SyncStatusAndLoadTests {
    private func inbox(_ scope: AccountScope = .all) -> ThreadQuery { ThreadQuery(scope: scope, mailbox: .system(.inbox)) }

    // MARK: Footer

    @Test func theCountOfADownloadEndsWithTheDownload() async throws {
        let harness = try Harness()
        let account = try await harness.add("alice@example.test", inbox: 1)
        let services = harness.services
        _ = await eventually { if case .synced = await services.aggregateStatus() { true } else { false } }

        await services.handle(SyncEvent(accountID: account.id, kind: .status(.syncing)))
        await services.handle(SyncEvent(accountID: account.id, kind: .progress(done: 20, total: 50)))
        #expect(await services.aggregateStatus() == .syncing(done: 20, total: 50))
        await services.handle(SyncEvent(accountID: account.id, kind: .progress(done: 50, total: 50)))
        // The rest of the cycle (drafts, the queued actions) is still "Syncing", with no count left over from the download.
        #expect(await services.aggregateStatus() == .syncing(done: 0, total: 0))
        await services.handle(SyncEvent(accountID: account.id, kind: .status(.idle(lastSync: Date(timeIntervalSince1970: 1_000)))))
        #expect(await services.aggregateStatus() == .synced(at: Date(timeIntervalSince1970: 1_000)))
    }

    @Test func aNewCycleDoesNotInheritTheLastDownloadsCount() async throws {
        let harness = try Harness()
        let account = try await harness.add("alice@example.test", inbox: 1)
        let services = harness.services
        await services.handle(SyncEvent(accountID: account.id, kind: .progress(done: 30, total: 50)))
        await services.handle(SyncEvent(accountID: account.id, kind: .status(.failed(message: "boom", retryable: true))))
        await services.handle(SyncEvent(accountID: account.id, kind: .status(.syncing)))
        #expect(await services.aggregateStatus() == .syncing(done: 0, total: 0))
    }

    @Test func theBackfillFillsTheInboxAndTheFooterReturnsToSynced() async throws {
        let harness = try Harness()
        let account = try await harness.add("alice@example.test", inbox: 250)
        let services = harness.services
        #expect(await eventually {
            (try? await harness.store.threads(in: .label(account.id, "INBOX"), limit: 1_000).threads.count) == 250
        })
        #expect(await eventually { if case .synced = await services.aggregateStatus() { true } else { false } })
    }

    @Test func aNewMessagesRowShowsItsSnippetDecoded() async throws {
        let harness = try Harness()
        let account = try await harness.add("alice@example.test", inbox: 1)
        harness.gmail("alice@example.test").addMessage(thread: "e1", body: "We&#39;re in &amp; out")
        await harness.services.syncAll()
        let source = await harness.services.makeDataSource()
        let query = ThreadQuery(scope: .account(account.id), mailbox: .system(.inbox))
        #expect(await eventually { await source.threads(for: query).count == 2 })
        let rows = await source.threads(for: query)
        #expect(rows.contains { $0.snippet == "We're in & out" })
    }

    // MARK: Updates

    @Test func aBurstOfPublishesLeavesAsFewUpdatesAsPossible() async throws {
        let hub = UpdateHub(interval: .milliseconds(60))
        let log = UpdateLog(hub.stream())
        let a = AccountID("a")
        let b = AccountID("b")
        for _ in 0..<40 { hub.publish([a]) }
        hub.publish([b])
        let updates = await log.settled()
        #expect(updates.count <= 3)
        #expect(updates.first?.changedAccounts == [a])
        #expect(updates.reduce(into: Set<AccountID>()) { $0.formUnion($1.changedAccounts) } == [a, b])
    }

}
