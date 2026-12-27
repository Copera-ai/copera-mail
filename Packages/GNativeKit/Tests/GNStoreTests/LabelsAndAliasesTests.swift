import Foundation
import GNCore
@testable import GNStore
import Testing

@Suite("Label management and aliases in the store") struct LabelsAndAliasesTests {
    private func record(_ id: String, thread: String, labels: [String], attachments: Bool = false) -> MessageHeaderRecord {
        MessageHeaderRecord(
            allmailUID: UInt32(id, radix: 16), messageID: id, threadID: thread, internalDate: Date(timeIntervalSince1970: 1_700_000_000),
            subject: "Subject", from: EmailAddress(name: "Carol", email: "carol@example.test"),
            labelIDs: labels, hasAttachments: attachments
        )
    }

    private func labels(_ ids: [String], _ account: AccountID) -> [Label] {
        LabelMappingFixture.system(account) + ids.map { Label(id: $0, accountID: account, name: $0, kind: .user) }
    }

    @Test func renamingAParentRewritesItsChildrenRowsAndLinks() async throws {
        let fixture = try await Fixture()
        let account = fixture.accountA.id
        try await fixture.store.replaceLabels(accountID: account, labels: labels(["Work", "Work/Reports", "Other"], account))
        try await fixture.store.upsertHeaders(accountID: account, records: [
            record("a1", thread: "t1", labels: ["Work", SystemLabel.inbox]),
            record("a2", thread: "t2", labels: ["Work/Reports"]),
            record("a3", thread: "t3", labels: ["Other"]),
        ])
        let threads = try await fixture.store.renameLabels(
            accountID: account, renames: [LabelRename(from: "Work", to: "Jobs"), LabelRename(from: "Work/Reports", to: "Jobs/Reports")]
        )
        #expect(Set(threads) == ["t1", "t2"])
        let ids = try await fixture.store.labels(accountID: account).filter { $0.kind == .user }.map(\.id)
        #expect(Set(ids) == ["Jobs", "Jobs/Reports", "Other"])
        #expect(try await fixture.store.labels(accountID: account).first { $0.id == "Jobs/Reports" }?.name == "Jobs/Reports")
        #expect(try await fixture.store.message(accountID: account, id: "a1")?.labelIDs.contains("Jobs") == true)
        #expect(try await fixture.store.message(accountID: account, id: "a1")?.labelIDs.contains("Work") == false)
        #expect(try await fixture.store.threads(in: .label(account, "Jobs/Reports"), limit: 10).threads.map(\.id) == ["t2"])
        #expect(try await fixture.store.threads(in: .label(account, "Work"), limit: 10).threads.isEmpty)
        // Unrelated labels and accounts keep their links.
        #expect(try await fixture.store.threads(in: .label(account, "Other"), limit: 10).threads.map(\.id) == ["t3"])
    }

    @Test func deletingALabelKeepsTheMessages() async throws {
        let fixture = try await Fixture()
        let account = fixture.accountA.id
        try await fixture.store.replaceLabels(accountID: account, labels: labels(["Work"], account))
        try await fixture.store.upsertHeaders(accountID: account, records: [record("b1", thread: "t1", labels: ["Work", SystemLabel.inbox])])
        let threads = try await fixture.store.removeLabel(accountID: account, id: "Work")
        #expect(threads == ["t1"])
        #expect(try await fixture.store.labels(accountID: account).contains { $0.id == "Work" } == false)
        #expect(try await fixture.store.message(accountID: account, id: "b1")?.labelIDs == [SystemLabel.inbox])
        #expect(try await fixture.store.threads(in: .label(account, SystemLabel.inbox), limit: 10).threads.map(\.id) == ["t1"])
    }

    @Test func aNewLabelIsListedBeforeAnyMessageHasIt() async throws {
        let fixture = try await Fixture()
        try await fixture.store.addLabel(accountID: fixture.accountA.id, name: "Fresh")
        try await fixture.store.addLabel(accountID: fixture.accountA.id, name: "Fresh")
        #expect(try await fixture.store.labels(accountID: fixture.accountA.id).filter { $0.id == "Fresh" }.count == 1)
    }

    @Test func aliasesKeepTheirOrderAndDropBlanksAndRepeats() async throws {
        let fixture = try await Fixture()
        let account = fixture.accountA.id
        try await fixture.store.setAliases(accountID: account, aliases: [
            EmailAddress(name: "Sales", email: "sales@example.test"), EmailAddress(email: " "),
            EmailAddress(name: nil, email: "ops@example.test"), EmailAddress(name: "Again", email: "SALES@example.test"),
        ])
        let stored = try await fixture.store.aliases(accountID: account)
        #expect(stored.map(\.email) == ["sales@example.test", "ops@example.test"])
        #expect(stored.map(\.name) == ["Sales", nil])
        #expect(try await fixture.store.aliases(accountID: fixture.accountB.id).isEmpty)
        try await fixture.store.setAliases(accountID: account, aliases: [])
        #expect(try await fixture.store.aliases(accountID: account).isEmpty)
    }

    @Test func theAttachmentFlagFromTheHeadersShowsOnTheThreadBeforeAnyBody() async throws {
        let fixture = try await Fixture()
        let account = fixture.accountA.id
        try await fixture.store.upsertHeaders(accountID: account, records: [
            record("c1", thread: "t1", labels: [SystemLabel.inbox], attachments: true),
            record("c2", thread: "t2", labels: [SystemLabel.inbox]),
        ])
        let list = try await fixture.store.threads(in: .label(account, SystemLabel.inbox), limit: 10).threads
        #expect(list.first { $0.id == "t1" }?.hasAttachments == true)
        #expect(list.first { $0.id == "t2" }?.hasAttachments == false)
        // Reading the body makes the answer exact: no real attachment, so the flag goes away.
        try await fixture.store.setAttachments(accountID: account, messageID: "c1", attachments: [])
        let after = try await fixture.store.threads(in: .label(account, SystemLabel.inbox), limit: 10).threads
        #expect(after.first { $0.id == "t1" }?.hasAttachments == false)
    }
}

/// The system label rows every account has (what the sync writes from its LIST).
enum LabelMappingFixture {
    static func system(_ account: AccountID) -> [Label] {
        [(SystemLabel.inbox, "Inbox"), (SystemLabel.unread, "Unread")].map { Label(id: $0.0, accountID: account, name: $0.1, kind: .system) }
    }
}
