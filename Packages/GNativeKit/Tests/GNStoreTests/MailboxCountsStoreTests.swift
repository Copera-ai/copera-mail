import Foundation
import GNCore
@testable import GNStore
import Testing

@Suite("Stored mailbox counts") struct MailboxCountsStoreTests {
    private let now = Date(timeIntervalSince1970: 1_700_000_000)

    @Test func setReplacesAndReportsChanges() async throws {
        let fixture = try await Fixture()
        let account = fixture.accountA.id
        let first = try await fixture.store.setMailboxCounts(accountID: account, counts: ["INBOX": MailboxCount(messages: 12_480, unread: 1_284)], now: now)
        #expect(first)
        let same = try await fixture.store.setMailboxCounts(accountID: account, counts: ["INBOX": MailboxCount(messages: 12_480, unread: 1_284)], now: now)
        #expect(!same)
        _ = try await fixture.store.setMailboxCounts(accountID: account, counts: ["INBOX": MailboxCount(messages: 12_481, unread: 1_285)], now: now)
        #expect(try await fixture.store.mailboxCounts(accountID: account)["INBOX"] == MailboxCount(messages: 12_481, unread: 1_285))
    }

    @Test func adjustMovesStoredCountsAndNeverGoesBelowZero() async throws {
        let fixture = try await Fixture()
        let account = fixture.accountA.id
        _ = try await fixture.store.setMailboxCounts(accountID: account, counts: ["INBOX": MailboxCount(messages: 3, unread: 1)], now: now)
        let moved = try await fixture.store.adjustMailboxCounts(
            accountID: account, deltas: ["INBOX": MailboxCount(messages: -1, unread: -1), "Work": MailboxCount(messages: 1, unread: 1)]
        )
        #expect(moved)
        var stored = try await fixture.store.mailboxCounts(accountID: account)
        #expect(stored["INBOX"] == MailboxCount(messages: 2, unread: 0))
        // A label the server has not answered for has nothing to adjust.
        #expect(stored["Work"] == nil)
        _ = try await fixture.store.adjustMailboxCounts(accountID: account, deltas: ["INBOX": MailboxCount(messages: -9, unread: -9)])
        stored = try await fixture.store.mailboxCounts(accountID: account)
        #expect(stored["INBOX"] == MailboxCount(messages: 0, unread: 0))
    }

    @Test func countsAreKeptPerAccount() async throws {
        let fixture = try await Fixture()
        _ = try await fixture.store.setMailboxCounts(accountID: fixture.accountA.id, counts: ["INBOX": MailboxCount(messages: 5, unread: 5)], now: now)
        #expect(try await fixture.store.mailboxCounts(accountID: fixture.accountB.id).isEmpty)
    }
}
