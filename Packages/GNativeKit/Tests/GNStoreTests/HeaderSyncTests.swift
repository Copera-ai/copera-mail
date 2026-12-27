import Foundation
import GNCore
@testable import GNStore
import GRDB
import Testing

private func record(
    _ uid: UInt32,
    thread: String? = nil,
    day: Double = 1,
    labels: [String] = ["INBOX", "UNREAD"],
    subject: String = "Subject",
    from: String = "carol@example.test"
) -> MessageHeaderRecord {
    MessageHeaderRecord(
        allmailUID: uid,
        messageID: String(uid, radix: 16),
        threadID: thread ?? "t\(uid)",
        internalDate: Fixture.day(day),
        sizeEstimate: 1_000,
        subject: subject,
        from: EmailAddress(name: "Carol Test", email: from),
        to: [EmailAddress(email: "alice@example.test")],
        rfcMessageID: "<m\(uid)@example.test>",
        labelIDs: labels
    )
}

@Suite("GNStore: IMAP header sync")
struct HeaderSyncTests {
    @Test func upsertStoresMessagesThreadsLabelsAndContacts() async throws {
        let fixture = try await Fixture()
        let id = fixture.accountA.id
        let summary = try await fixture.store.upsertHeaders(
            accountID: id,
            records: [
                record(1, thread: "abc", day: 1),
                record(2, thread: "abc", day: 3, subject: "Re: Subject", from: "dan@example.test"),
                record(3, day: 2, labels: ["TRASH"]),
            ]
        )
        #expect(summary.insertedMessageIDs == ["1", "2", "3"])
        #expect(summary.updatedCount == 0)
        let thread = try #require(await fixture.store.thread(accountID: id, id: "abc"))
        #expect(thread.messageCount == 2 && thread.unreadCount == 2)
        #expect(thread.subject == "Subject")
        #expect(thread.participants.map(\.email) == ["carol@example.test", "dan@example.test"])
        #expect(try await fixture.store.allMailUIDs(accountID: id) == [1, 2, 3])
        #expect(try await fixture.store.allMailUIDs(accountID: id, messageIDs: ["2", "nope"]) == ["2": 2])
        let inbox = try await fixture.store.threads(in: Mailbox.label(id, "INBOX"))
        #expect(inbox.threads.map(\.id) == ["abc"])
        #expect(try await fixture.store.suggestions(accountID: id, prefix: "carol@").count == 1)
        #expect(try await fixture.store.search(SearchQuery(terms: [SearchTerm("subject")], accountIDs: [id])).isEmpty == false)
    }

    @Test func knownMessagesOnlyRefreshUIDAndLabels() async throws {
        let fixture = try await Fixture()
        let id = fixture.accountA.id
        try await fixture.store.upsertHeaders(accountID: id, records: [record(1, thread: "abc")])
        var again = record(9, thread: "abc", labels: ["INBOX", "STARRED"], subject: "Changed")
        again.messageID = "1"
        let summary = try await fixture.store.upsertHeaders(accountID: id, records: [again])
        #expect(summary.insertedMessageIDs.isEmpty && summary.updatedCount == 1)
        let message = try #require(await fixture.store.message(accountID: id, id: "1"))
        #expect(message.subject == "Subject")
        #expect(message.labelIDs == ["INBOX", "STARRED"])
        #expect(try await fixture.store.allMailUIDs(accountID: id) == [9])
        #expect(try await fixture.store.thread(accountID: id, id: "abc")?.unreadCount == 0)
    }

    @Test func aMessageCanMoveToAnotherThreadAndTheOldOneIsDropped() async throws {
        let fixture = try await Fixture()
        let id = fixture.accountA.id
        try await fixture.store.upsertHeaders(accountID: id, records: [record(1, thread: "old")])
        var moved = record(1, thread: "new")
        moved.messageID = "1"
        try await fixture.store.upsertHeaders(accountID: id, records: [moved])
        #expect(try await fixture.store.thread(accountID: id, id: "old") == nil)
        #expect(try await fixture.store.thread(accountID: id, id: "new")?.messageCount == 1)
    }

    @Test func aReusedUIDIsReleasedFromTheStaleMessage() async throws {
        let fixture = try await Fixture()
        let id = fixture.accountA.id
        try await fixture.store.upsertHeaders(accountID: id, records: [record(1)])
        var other = record(1)
        other.messageID = "ff"
        try await fixture.store.upsertHeaders(accountID: id, records: [other])
        #expect(try await fixture.store.allMailUIDs(accountID: id) == [1])
        #expect(try await fixture.store.allMailUIDs(accountID: id, messageIDs: ["1", "ff"]) == ["ff": 1])
    }

    @Test func uidsAreUniquePerAccountNotAcrossAccounts() async throws {
        let fixture = try await Fixture()
        try await fixture.store.upsertHeaders(accountID: fixture.accountA.id, records: [record(1)])
        try await fixture.store.upsertHeaders(accountID: fixture.accountB.id, records: [record(1)])
        #expect(try await fixture.store.allMailUIDs(accountID: fixture.accountA.id) == [1])
        #expect(try await fixture.store.allMailUIDs(accountID: fixture.accountB.id) == [1])
        await #expect(throws: StoreError.accountNotFound(AccountID("ghost"))) {
            try await fixture.store.upsertHeaders(accountID: AccountID("ghost"), records: [record(2)])
        }
    }

    @Test func labelDeltasApplyByUIDAndSkipUnknownOnes() async throws {
        let fixture = try await Fixture()
        let id = fixture.accountA.id
        try await fixture.store.upsertHeaders(accountID: id, records: [record(1, thread: "t"), record(2, thread: "t")])
        let changes = try await fixture.store.applyLabelDeltas(
            accountID: id,
            deltas: [
                LabelDelta(allmailUID: 1, add: ["STARRED"], remove: ["UNREAD"]),
                LabelDelta(allmailUID: 99, add: ["X"]),
                LabelDelta(allmailUID: 2, remove: ["Nope"]),
            ]
        )
        #expect(changes == [OperationChange(messageID: "1", add: ["STARRED"], remove: ["UNREAD"])])
        #expect(try await fixture.store.thread(accountID: id, id: "t")?.unreadCount == 1)
    }

    @Test func settingLabelsReplacesTheSetAndReportsTheDiff() async throws {
        let fixture = try await Fixture()
        let id = fixture.accountA.id
        try await fixture.store.upsertHeaders(accountID: id, records: [record(1, labels: ["INBOX", "UNREAD", "Work"]), record(2, labels: ["INBOX"])])
        let changes = try await fixture.store.setLabels(accountID: id, labelsByUID: [1: ["INBOX", "Home"], 2: ["INBOX"], 77: ["INBOX"]])
        #expect(changes.count == 1)
        #expect(Set(changes[0].add) == ["Home"] && Set(changes[0].remove) == ["UNREAD", "Work"])
        #expect(try await fixture.store.message(accountID: id, id: "1")?.labelIDs == ["Home", "INBOX"])
    }

    @Test func deletingByUIDRefreshesThreadsAndIgnoresUnknownOnes() async throws {
        let fixture = try await Fixture()
        let id = fixture.accountA.id
        try await fixture.store.upsertHeaders(accountID: id, records: [record(1, thread: "t"), record(2, thread: "t", day: 2), record(3)])
        let deleted = try await fixture.store.deleteMessages(accountID: id, allmailUIDs: [2, 3, 500])
        #expect(deleted == 2)
        #expect(try await fixture.store.thread(accountID: id, id: "t")?.messageCount == 1)
        #expect(try await fixture.store.thread(accountID: id, id: "t3") == nil)
        #expect(try await fixture.store.allMailUIDs(accountID: id) == [1])
    }

    @Test func operationsQueueRoundTrips() async throws {
        let fixture = try await Fixture()
        let id = fixture.accountA.id
        try await fixture.store.upsertHeaders(accountID: id, records: [record(1)])
        let change = OperationChange(messageID: "1", remove: ["INBOX"])
        let entry = try #require(await fixture.store.record(accountID: id, kind: .archive, changes: [change]))
        #expect(try await fixture.store.pendingOperations(accountID: id).map(\.id) == [entry.id])
        try await fixture.store.markInFlight(operationID: entry.id)
        try await fixture.store.markApplied(operationID: entry.id)
        #expect(try await fixture.store.pendingOperations(accountID: id).isEmpty)
    }

    @Test func batchOf500HeadersStoresInUnder50Milliseconds() async throws {
        let fixture = try await Fixture()
        func batch(from first: UInt32) -> [MessageHeaderRecord] {
            (first..<(first + 500)).map { uid in
                record(
                    uid, thread: "t\(uid % 300)", day: Double(uid % 700), labels: ["INBOX", "UNREAD", "Label\(uid % 5)"],
                    subject: "Fictitious subject \(uid)"
                )
            }
        }
        // Warm-up on a different account so statement caches and the page cache are primed without helping the measured batch.
        try await fixture.store.upsertHeaders(accountID: fixture.accountB.id, records: batch(from: 1))
        // Best of three fresh accounts: the test suites run in parallel, so one run can be slowed by a busy CPU.
        let records = batch(from: 1)
        let clock = ContinuousClock()
        var best = Duration.seconds(10)
        for index in 0..<3 {
            let account = Account(id: AccountID("bench-\(index)"), email: "bench\(index)@example.test", name: "Bench")
            try await fixture.store.save(account: account)
            let elapsed = try await clock.measure { try await fixture.store.upsertHeaders(accountID: account.id, records: records) }
            #expect(try await fixture.store.allMailUIDs(accountID: account.id).count == 500)
            best = min(best, elapsed)
        }
        #expect(best < .milliseconds(50), "500 headers took \(best)")
    }
}

@Suite("GNStore: schema reset")
struct SchemaResetTests {
    @Test func aDatabaseFromAnOlderBuildIsDeletedAndRecreated() async throws {
        let root = FileManager.default.temporaryDirectory.appending(path: "copera-mail-reset-\(UUID().uuidString)", directoryHint: .isDirectory)
        defer { try? FileManager.default.removeItem(at: root) }
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        let url = root.appending(path: "mail.sqlite", directoryHint: .notDirectory)
        let old = try DatabaseQueue(path: url.path(percentEncoded: false))
        try await old.write { db in
            try db.execute(sql: "CREATE TABLE sync_state (history_id INTEGER); CREATE TABLE grdb_migrations (identifier TEXT PRIMARY KEY)")
            try db.execute(sql: "INSERT INTO grdb_migrations VALUES ('v1')")
            try db.execute(sql: "PRAGMA user_version = 1")
        }
        let staleBlobs = root.appending(path: "blobs", directoryHint: .isDirectory)
        try FileManager.default.createDirectory(at: staleBlobs, withIntermediateDirectories: true)
        try Data("x".utf8).write(to: staleBlobs.appending(path: "1"))

        let store = try MailStore.open(at: url)
        let tables = try await store.writer.read { db in try String.fetchAll(db, sql: "SELECT name FROM sqlite_master WHERE type = 'table'") }
        #expect(!tables.contains("sync_state") && !tables.contains("mailbox_pages") && !tables.contains("filters"))
        #expect(tables.contains("mailbox_sync_state"))
        #expect(try await store.writer.read { db in try Int32.fetchOne(db, sql: "PRAGMA user_version") } == Schema.version)
        #expect(!FileManager.default.fileExists(atPath: staleBlobs.appending(path: "1").path(percentEncoded: false)))
    }

    @Test func aCurrentDatabaseIsKept() async throws {
        let (store, root) = try MailStore.temporary()
        defer { try? FileManager.default.removeItem(at: root) }
        try await store.save(account: Account(email: "walt@example.test", name: "Walt"))
        let reopened = try MailStore.open(at: root.appending(path: "mail.sqlite", directoryHint: .notDirectory))
        #expect(try await reopened.accounts().count == 1)
    }

    @Test func schemaHasNoRestTraces() async throws {
        let store = try MailStore.inMemory()
        let columns = try await store.writer.read { db -> Set<String> in
            var found: Set<String> = []
            for table in ["threads", "messages", "attachments", "contacts"] {
                for row in try Row.fetchAll(db, sql: "PRAGMA table_info(\(table))") { found.insert("\(table).\(row["name"] as String)") }
            }
            return found
        }
        #expect(!columns.contains("threads.history_id") && !columns.contains("messages.history_id"))
        #expect(!columns.contains("attachments.attachment_id") && !columns.contains("contacts.resource_name"))
        #expect(columns.contains("messages.allmail_uid") && columns.contains("attachments.part_id"))
        #expect(Set(["contacts.email", "contacts.name", "contacts.last_seen", "contacts.count"]).isSubset(of: columns))
    }
}
