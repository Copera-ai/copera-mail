import Foundation
import GNCore
@testable import GNStore
import Testing

@Suite("GNStore: accounts, sync state, labels")
struct AccountsTests {
    @Test func moduleName() {
        #expect(GNStoreModule.name == "GNStore")
    }

    @Test func accountsKeepOrderAndStableID() async throws {
        let fixture = try await Fixture()
        var renamed = fixture.accountA
        renamed.email = "alice.new@example.test"
        try await fixture.store.save(account: renamed)
        let accounts = try await fixture.store.accounts()
        #expect(accounts.map(\.id) == [fixture.accountA.id, fixture.accountB.id])
        #expect(accounts.first?.email == "alice.new@example.test")
    }

    @Test func mailboxSyncStateRoundTripsPerMailbox() async throws {
        let fixture = try await Fixture()
        let id = fixture.accountA.id
        let modseq = UInt64(Int64.max) + 5
        let allMail = MailboxSyncState(
            accountID: id, mailbox: "[Gmail]/All Mail", uidValidity: 4_000_000_000, uidNext: 91, highestModSeq: modseq,
            backfillLowUID: 40, updatedAt: Fixture.day(2)
        )
        let inbox = MailboxSyncState(accountID: id, mailbox: "INBOX", uidValidity: 7, uidNext: 3, updatedAt: Fixture.day(2))
        try await fixture.store.setMailboxSyncState(allMail)
        try await fixture.store.setMailboxSyncState(inbox)
        #expect(try await fixture.store.mailboxSyncState(accountID: id, mailbox: "[Gmail]/All Mail") == allMail)
        #expect(try await fixture.store.mailboxSyncStates(accountID: id) == [inbox, allMail])
        #expect(try await fixture.store.mailboxSyncState(accountID: fixture.accountB.id, mailbox: "INBOX") == nil)
        var advanced = inbox
        advanced.uidNext = 9
        try await fixture.store.setMailboxSyncState(advanced)
        #expect(try await fixture.store.mailboxSyncState(accountID: id, mailbox: "INBOX")?.uidNext == 9)
        try await fixture.store.removeMailboxSyncState(accountID: id, mailbox: "INBOX")
        #expect(try await fixture.store.mailboxSyncState(accountID: id, mailbox: "INBOX") == nil)
    }

    @Test func accountsKeepTheirProvider() async throws {
        let fixture = try await Fixture()
        #expect(try await fixture.store.account(id: fixture.accountA.id)?.provider == .gmailAppPassword)
    }

    @Test func labelsAreReplacedPerAccount() async throws {
        let fixture = try await Fixture()
        let inbox = Label(id: "INBOX", accountID: fixture.accountA.id, name: "INBOX", kind: .system)
        let work = Label(id: "Work", accountID: fixture.accountA.id, name: "Work", colorBackground: "#ffffff", listVisibility: .showIfUnread)
        try await fixture.store.replaceLabels(accountID: fixture.accountA.id, labels: [inbox, work])
        let inboxB = Label(id: "INBOX", accountID: fixture.accountB.id, name: "INBOX", kind: .system)
        try await fixture.store.replaceLabels(accountID: fixture.accountB.id, labels: [inboxB])
        try await fixture.store.replaceLabels(accountID: fixture.accountA.id, labels: [work])
        let labels = try await fixture.store.labels(accountID: fixture.accountA.id)
        #expect(labels == [work])
        #expect(try await fixture.store.labels(accountID: fixture.accountB.id).count == 1)
    }

    @Test func systemLabelsKeepTheirImapRole() async throws {
        let fixture = try await Fixture()
        let id = fixture.accountA.id
        let labels = [
            Label(id: "INBOX", accountID: id, name: "INBOX", kind: .system),
            Label(id: "TRASH", accountID: id, name: "[Gmail]/Trash", kind: .system),
            Label(id: "ALL", accountID: id, name: "[Gmail]/All Mail", kind: .system),
            Label(id: "UNREAD", accountID: id, name: "Unread", kind: .system),
            Label(id: "Work", accountID: id, name: "Work"),
        ]
        try await fixture.store.replaceLabels(accountID: id, labels: labels)
        #expect(try await fixture.store.systemRoles(accountID: id) == ["INBOX": "inbox", "TRASH": "trash", "ALL": "all"])
    }

    @Test func writesForUnknownAccountsFail() async throws {
        let fixture = try await Fixture()
        let ghost = AccountID("ghost")
        await #expect(throws: StoreError.accountNotFound(ghost)) {
            try await fixture.store.setMailboxSyncState(MailboxSyncState(accountID: ghost, mailbox: "INBOX"))
        }
    }

    @Test func opensAWalPoolOnDisk() async throws {
        let (store, root) = try MailStore.temporary()
        defer { try? FileManager.default.removeItem(at: root) }
        let mode = try await store.writer.read { db in try String.fetchOne(db, sql: "PRAGMA journal_mode") }
        #expect(mode == "wal")
        try await store.save(account: Account(email: "walt@example.test", name: "Walt"))
        #expect(try await store.accounts().count == 1)
    }
}
