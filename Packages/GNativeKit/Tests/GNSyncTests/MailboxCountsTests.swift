import Foundation
import GNCore
@testable import GNImap
@testable import GNStore
@testable import GNSync
import Testing

@Suite("Exact mailbox counts from IMAP STATUS") struct MailboxCountsTests {
    private func counts(_ env: Env) async throws -> [String: MailboxCount] {
        try await env.store.mailboxCounts(accountID: env.id)
    }

    @Test func aCycleStoresTheServersNumbersAndAnnouncesThem() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        env.seed(4)
        env.gmail.addMessage(thread: "a99", flags: ["\\Seen"])
        await env.cycle()
        let stored = try await counts(env)
        #expect(stored[SystemLabel.inbox] == MailboxCount(messages: 5, unread: 4))
        #expect(stored[MailStore.allMailCountKey]?.messages == 5)
        #expect(stored[SystemLabel.spam] == MailboxCount(messages: 0, unread: 0))
        #expect(await env.log.events.contains { $0.kind == .countsChanged })
    }

    @Test func aLocalEditAdjustsTheNumbersUntilTheServerAgrees() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        let ids = env.seed(3)
        await env.cycle()
        #expect(try await counts(env)[SystemLabel.inbox] == MailboxCount(messages: 3, unread: 3))
        let thread = try #require(try await env.store.message(accountID: env.id, id: ids[0])).threadID
        try await env.sync.markRead([thread])
        #expect(try await counts(env)[SystemLabel.inbox] == MailboxCount(messages: 3, unread: 2))
        try await env.sync.archive([thread])
        #expect(try await counts(env)[SystemLabel.inbox] == MailboxCount(messages: 2, unread: 2))
        // The upload happens, the next STATUS answers with the same numbers.
        env.clock.advance(2)
        await env.cycle()
        env.clock.advance(2)
        await env.cycle()
        #expect(try await counts(env)[SystemLabel.inbox] == MailboxCount(messages: 2, unread: 2))
    }

    @Test func serverNumbersWaitWhileActionsAreStillQueued() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        let ids = env.seed(2)
        await env.cycle()
        let thread = try #require(try await env.store.message(accountID: env.id, id: ids[0])).threadID
        try await env.sync.markRead([thread])
        // Not flushed yet (younger than flushDelay): the server still says 2 unread, the sidebar keeps 1.
        await env.cycle()
        #expect(try await counts(env)[SystemLabel.inbox]?.unread == 1)
    }

    @Test func aStatusRefreshDoesNotTouchTheCycleCalls() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        env.seed(1)
        await env.cycle()
        #expect(!env.gmail.calls.contains { $0.hasPrefix("status") })
    }
}
