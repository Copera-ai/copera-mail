import Foundation
import GNAppCore
import GNCore
import Testing

actor FakeMailIsland: MailIslandPresenting {
    private(set) var shown: [MailIslandItem] = []

    func present(_ item: MailIslandItem) async { shown.append(item) }
}

/// SW-86: where a new message shows (notch, Notification Center, both, none), from the global choice or the inbox's own.
@Suite(.serialized) struct NotificationDeliveryTests {
    struct Case: Sendable, CustomTestStringConvertible {
        var global: NotificationDelivery
        var override: NotificationDelivery?
        var globalSound = NotificationSound.standard
        var accountSound = NotificationSound.standard
        var effective: NotificationDelivery { override ?? global }
        var testDescription: String { "global=\(global) override=\(override.map { "\($0)" } ?? "nil") sound=\(globalSound)/\(accountSound)" }
    }

    static let cases: [Case] = NotificationDelivery.allCases.flatMap { delivery in
        [
            Case(global: delivery, override: nil),
            // The global choice is the opposite one, so only the override can explain what happens.
            Case(global: delivery == .none ? .system : .none, override: delivery),
        ]
    }

    private func arrange(_ item: Case) async throws -> (Harness, FakeMailIsland, Account) {
        let island = FakeMailIsland()
        let harness = try Harness { $0.mailIsland = island }
        let account = try await harness.add("bob@example.test", inbox: 1)
        let defaults = try #require(UserDefaults(suiteName: harness.suite))
        let storage = PreferencesStorage(defaults: defaults)
        var app = storage.loadApp()
        app.notifications.delivery = item.global
        app.notifications.sound = item.globalSound
        storage.saveApp(app, replacing: AppPreferences())
        var prefs = storage.account(account.id)
        prefs.delivery = item.override
        prefs.sound = item.accountSound
        storage.save(prefs, for: account.id)
        return (harness, island, account)
    }

    private func receive(_ harness: Harness, _ account: Account, subject: String = "Fictitious hello") async throws {
        harness.gmail("bob@example.test").addMessage(thread: "d01", subject: subject, from: "dana@example.test")
        let sync = try #require(await harness.services.sync(for: account.id))
        await sync.syncNow()
    }

    @Test(arguments: cases) func routesEachDeliveryToTheRightPlaces(_ item: Case) async throws {
        let (harness, island, account) = try await arrange(item)
        try await receive(harness, account)
        let delivery = item.effective
        if delivery != .none {
            #expect(await eventually { await harness.notifications.posted.count + island.shown.count > 0 })
        }
        try? await Task.sleep(for: .milliseconds(300))
        let posted = await harness.notifications.posted
        let shown = await island.shown
        #expect(posted.count == (delivery.showsInSystem ? 1 : 0))
        #expect(shown.count == (delivery.showsInNotch ? 1 : 0))
        for note in posted {
            #expect(note.payload.accountID == account.id)
            #expect(note.playsSound == true)
        }
        for entry in shown {
            #expect(entry.accountID == account.id && entry.threadID == "d01" && entry.mailbox == "INBOX")
            #expect(entry.subject == "Fictitious hello")
            // Notch-only has to make the sound itself; with Notification Center only the system does.
            #expect(entry.playsSound == !delivery.showsInSystem)
        }
    }

    @Test func aSilentGlobalOrAccountSoundSilencesBothPaths() async throws {
        for (global, account) in [(NotificationSound.none, NotificationSound.standard), (.standard, .none)] {
            for delivery in [NotificationDelivery.notch, .notchAndSystem] {
                let (harness, island, acct) = try await arrange(Case(global: delivery, override: nil, globalSound: global, accountSound: account))
                try await receive(harness, acct)
                #expect(await eventually { await harness.notifications.posted.count + island.shown.count > 0 })
                try? await Task.sleep(for: .milliseconds(200))
                #expect(await island.shown.allSatisfy { !$0.playsSound })
                #expect(await harness.notifications.posted.allSatisfy { !$0.playsSound })
            }
        }
    }

    @Test func deliveryNeverOverridesTheReasonsNotToNotify() async throws {
        let (harness, island, account) = try await arrange(Case(global: .notchAndSystem, override: nil))
        let defaults = try #require(UserDefaults(suiteName: harness.suite))
        let storage = PreferencesStorage(defaults: defaults)
        var prefs = storage.account(account.id)
        prefs.notify = .none
        storage.save(prefs, for: account.id)
        try await receive(harness, account)
        try? await Task.sleep(for: .milliseconds(300))
        #expect(await harness.notifications.posted.isEmpty)
        #expect(await island.shown.isEmpty)
    }

    struct CodeRow: Sendable {
        var display: LoginCodeDisplay
        var delivery: NotificationDelivery
        var system: Int
        var island: Int
    }

    @Test(arguments: [
        CodeRow(display: .notch, delivery: .notch, system: 0, island: 0),
        CodeRow(display: .notch, delivery: .notchAndSystem, system: 1, island: 0),
        CodeRow(display: .hud, delivery: .notch, system: 0, island: 1),
        CodeRow(display: .notification, delivery: .notch, system: 0, island: 1),
        CodeRow(display: .hud, delivery: .notchAndSystem, system: 1, island: 1),
        CodeRow(display: .notification, delivery: .system, system: 1, island: 0),
    ]) func aMessageWithACodeIsShownOnceWhereverTheCodeDisplayLeavesItOut(_ row: CodeRow) async throws {
        let (display, delivery, systemCount, islandCount) = (row.display, row.delivery, row.system, row.island)
        let (harness, island, account) = try await arrange(Case(global: delivery, override: nil))
        let defaults = try #require(UserDefaults(suiteName: harness.suite))
        let storage = PreferencesStorage(defaults: defaults)
        var app = storage.loadApp()
        app.general.loginCodeDisplay = display
        storage.saveApp(app, replacing: storage.loadApp())
        harness.gmail("bob@example.test").addMessage(
            thread: "c01", subject: "Your verification code", from: "no-reply@example.test", body: "Your verification code is 482913. It expires in 10 minutes."
        )
        let sync = try #require(await harness.services.sync(for: account.id))
        await sync.syncNow()
        #expect(await eventually { await harness.notifications.posted.count + island.shown.count >= systemCount + islandCount })
        try? await Task.sleep(for: .milliseconds(300))
        #expect(await harness.notifications.posted.count == systemCount)
        #expect(await island.shown.count == islandCount)
    }
}
