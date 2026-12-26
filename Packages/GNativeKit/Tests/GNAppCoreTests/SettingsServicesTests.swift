import Foundation
import GNAppCore
import GNCore
import GNStore
import Testing

import Synchronization

private final class LoginBox: Sendable {
    private let items = Mutex<[LoginCodeArrival]>([])
    var all: [LoginCodeArrival] { items.withLock { $0 } }
    func append(_ arrival: LoginCodeArrival) { items.withLock { $0.append(arrival) } }
}

@Suite(.serialized) struct SettingsServicesTests {
    @Test func resettingTheCacheKeepsTheAccountsAndDownloadsTheMailAgain() async throws {
        let harness = try Harness()
        let account = try await harness.add("alice@example.test", inbox: 2)
        try await harness.services.resetCache()
        #expect(try await harness.store.accounts().map(\.id) == [account.id])
        let source = await harness.services.makeDataSource()
        #expect(await eventually { await source.threads(for: ThreadQuery(scope: .all, mailbox: .system(.inbox))).count == 2 })
        #expect(try harness.credentials.load(forEmail: "alice@example.test") != nil)
    }

    @Test func theTestNotificationIsPostedForTheFirstAccount() async throws {
        let harness = try Harness()
        let account = try await harness.add("alice@example.test")
        await harness.services.postTestNotification()
        let posted = await harness.notifications.posted
        #expect(posted.count == 1 && posted.first?.payload.accountID == account.id)
    }

    @Test func aSignInCodeInNewMailIsPublishedForTheHUD() async throws {
        let harness = try Harness()
        let account = try await harness.add("alice@example.test")
        let arrivals = LoginBox()
        let stream = harness.services.loginCodes
        let reader = Task { for await arrival in stream { arrivals.append(arrival) } }
        defer { reader.cancel() }
        let gmail = harness.gmail("alice@example.test")
        gmail.addMessage(
            thread: "c1", subject: "Your verification code", from: "Forge <no-reply@example.test>", body: "Your verification code is 482913. It expires soon."
        )
        gmail.addMessage(thread: "c2", subject: "Lunch?", body: "Are we still on for noon?")
        await harness.services.syncAll()
        #expect(await eventually { !arrivals.all.isEmpty })
        #expect(arrivals.all.count == 1)
        #expect(arrivals.all.first?.kind == .code("482913") && arrivals.all.first?.accountID == account.id)
    }

    @Test func cacheUsageListsTheAccountsWithData() async throws {
        let harness = try Harness()
        let account = try await harness.add("alice@example.test", inbox: 1)
        let usage = try await harness.services.cacheUsage()
        #expect(usage.contains { $0.accountID == account.id })
    }
}
