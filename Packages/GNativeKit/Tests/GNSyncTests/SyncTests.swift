import Foundation
import GNCore
@testable import GNImap
import GNMime
@testable import GNStore
@testable import GNSync
import Testing

@Suite("Sync over IMAP") struct SyncTests {
    private func waitUntil(_ timeout: Duration = .seconds(5), _ condition: () async throws -> Bool) async throws -> Bool {
        let deadline = ContinuousClock.now + timeout
        while ContinuousClock.now < deadline {
            if try await condition() { return true }
            try await Task.sleep(for: .milliseconds(10))
        }
        return try await condition()
    }

    // MARK: First sync

    @Test func firstPaintShowsTheNewestHundredInboxMessagesAndTheLabels() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        let ids = env.seed(150)
        await env.cycle()
        let stored = try await env.store.allMailUIDs(accountID: env.id).count
        #expect(stored == 100)
        #expect(try await env.store.message(accountID: env.id, id: ids[0]) != nil)
        #expect(try await env.store.message(accountID: env.id, id: ids[149]) == nil)
        let labels = try await env.store.labels(accountID: env.id).map(\.id)
        #expect(labels.contains("Receipts"))
        #expect(labels.contains("INBOX"))
        #expect(!labels.contains("[Gmail]"))
        let state = try await env.store.mailboxSyncState(accountID: env.id, mailbox: FakeGmail.allMail)
        #expect(state?.uidValidity == 1)
    }

    @Test func backfillFillsAllMailNewestFirstInWindowsAndRecordsProgress() async throws {
        let env = try await Env { $0.backfillBatch = 40; $0.backfillWindows = 2 }
        env.seed(150)
        await env.cycle()
        let finished = await env.log.wait { events in
            events.contains { if case let .progress(done, total) = $0.kind { done >= total && total > 0 } else { false } }
        }
        #expect(finished)
        #expect(try await env.store.allMailUIDs(accountID: env.id).count == 150)
        let state = try await env.store.mailboxSyncState(accountID: env.id, mailbox: FakeGmail.allMail)
        #expect(state?.backfillLowUID == 1)
    }

    @Test func backfillResumesFromTheStoredLowUID() async throws {
        let paint = try await Env { $0.backfillEnabled = false }
        paint.seed(150)
        await paint.cycle()
        #expect(try await paint.store.allMailUIDs(accountID: paint.id).count == 100)
        var config = SyncConfig()
        config.prefetch.isEnabled = { false }
        config.idleEnabled = false
        let second = AccountSync(
            accountID: paint.id, server: paint.gmail, submitter: paint.gmail, store: paint.store, config: config, clock: paint.clock.syncClock
        )
        _ = await second.syncNow()
        #expect(try await waitUntil { try await paint.store.allMailUIDs(accountID: paint.id).count == 150 })
        await second.stop()
    }

    // MARK: Incremental

    @Test func newMailIsInsertedAnnouncedAndItsTextIsRead() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        env.seed(3)
        await env.cycle()
        let fresh = env.gmail.addMessage(thread: "a01", subject: "Your code", body: "Your verification code is 482913.")
        await env.cycle()
        let announced = await env.log.newMessages
        #expect(announced.count == 1)
        #expect(announced.first?.messageID == fresh)
        #expect(announced.first?.bodyText.contains("482913") == true)
        #expect(announced.first?.subject == "Your code")
        #expect(try await env.labels(of: fresh).contains(SystemLabel.unread))
        #expect(try await env.inbox().count == 4)
    }

    @Test func flagAndLabelChangesOnTheServerReachTheStore() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        let ids = env.seed(3)
        await env.cycle()
        #expect(try await env.labels(of: ids[0]).contains(SystemLabel.unread))
        env.gmail.mutate(hex: ids[0]) { $0.flags.formUnion(["\\Seen", "\\Flagged"]) }
        env.gmail.mutate(hex: ids[1]) { $0.labels.remove("\\Inbox") }
        await env.cycle()
        let first = try await env.labels(of: ids[0])
        #expect(!first.contains(SystemLabel.unread))
        #expect(first.contains(SystemLabel.starred))
        #expect(!(try await env.labels(of: ids[1])).contains(SystemLabel.inbox))
    }

    @Test func expungedMessagesLeaveTheStoreOnTheNextSweep() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        let ids = env.seed(3)
        await env.cycle()
        env.gmail.expunge(hex: ids[1])
        env.clock.advance(10)
        await env.cycle()
        #expect(try await env.store.message(accountID: env.id, id: ids[1]) != nil)
        env.clock.advance(400)
        await env.cycle()
        #expect(try await env.store.message(accountID: env.id, id: ids[1]) == nil)
        #expect(try await env.store.message(accountID: env.id, id: ids[0]) != nil)
    }

    @Test func aChangedUIDValidityResyncsWithoutDuplicates() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        let ids = env.seed(3)
        await env.cycle()
        env.gmail.bumpUIDValidity()
        await env.cycle()
        let state = try await env.store.mailboxSyncState(accountID: env.id, mailbox: FakeGmail.allMail)
        #expect(state?.uidValidity == 2)
        #expect(try await env.store.allMailUIDs(accountID: env.id).count == 3)
        #expect(try await env.store.message(accountID: env.id, id: ids[2]) != nil)
    }

    @Test func trashAndSpamAreSyncedByIdentityAndLeaveWhenGone() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        env.seed(2)
        let bin = env.gmail.addMessage(thread: "b01", labels: [], flags: ["\\Seen"], box: FakeGmail.trash)
        let junk = env.gmail.addMessage(thread: "b02", labels: [], box: FakeGmail.spam)
        await env.cycle()
        #expect(try await env.labels(of: bin).contains(SystemLabel.trash))
        #expect(try await env.labels(of: junk).contains(SystemLabel.spam))
        #expect(!(try await env.store.allMailUIDs(accountID: env.id)).contains { _ in false })
        env.gmail.expunge(hex: bin)
        env.clock.advance(400)
        await env.cycle()
        #expect(try await env.store.message(accountID: env.id, id: bin) == nil)
        #expect(try await env.store.message(accountID: env.id, id: junk) != nil)
    }

    @Test func idleTriggersACycleThatInsertsNewMail() async throws {
        let env = try await Env { $0.backfillEnabled = false; $0.idleEnabled = true }
        env.seed(2)
        await env.sync.start()
        #expect(try await waitUntil { try await env.inbox().count == 2 })
        #expect(try await waitUntil { env.gmail.calls.contains("idle INBOX") })
        let fresh = env.gmail.addMessage(thread: "a02", subject: "Ping")
        env.gmail.pushIdle()
        #expect(try await waitUntil { try await env.store.message(accountID: env.id, id: fresh) != nil })
        await env.sync.stop()
    }

    // MARK: Actions

    private func thread(of id: String, _ env: Env) async throws -> String {
        try #require(try await env.store.message(accountID: env.id, id: id)).threadID
    }

    private func flush(_ env: Env) async {
        env.clock.advance(2)
        await env.cycle()
    }

    @Test func readStarAndArchiveBecomeFlagsAndLabels() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        let ids = env.seed(3)
        await env.cycle()
        let thread = try await thread(of: ids[0], env)
        try await env.sync.markRead([thread])
        try await env.sync.star([thread])
        try await env.sync.archive([thread])
        await flush(env)
        let server = try #require(env.gmail.message(ids[0]))
        #expect(server.flags.isSuperset(of: ["\\Seen", "\\Flagged"]))
        #expect(!server.labels.contains("\\Inbox"))
        #expect(try await env.store.pendingOperations(accountID: env.id).isEmpty)
        try await env.sync.markUnread([thread])
        await flush(env)
        #expect(env.gmail.message(ids[0])?.flags.contains("\\Seen") == false)
    }

    @Test func trashMovesTheMessageAndRestoreBringsItBack() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        let ids = env.seed(3)
        await env.cycle()
        let thread = try await thread(of: ids[0], env)
        try await env.sync.trash([thread])
        await flush(env)
        #expect(env.gmail.message(ids[0])?.box == FakeGmail.trash)
        #expect(try await env.labels(of: ids[0]).contains(SystemLabel.trash))
        try await env.sync.move([thread], to: SystemLabel.inbox, from: SystemLabel.trash)
        await flush(env)
        #expect(env.gmail.message(ids[0])?.box == FakeGmail.allMail)
        #expect(env.gmail.message(ids[0])?.labels.contains("\\Inbox") == true)
    }

    @Test func aUserLabelIsAnXGMLabel() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        let ids = env.seed(2)
        await env.cycle()
        let thread = try await thread(of: ids[0], env)
        try await env.sync.move([thread], to: "Receipts")
        await flush(env)
        let labels = try #require(env.gmail.message(ids[0])).labels
        #expect(labels.contains("Receipts"))
        #expect(!labels.contains("\\Inbox"))
    }

    // MARK: Bodies and attachments

    @Test func openingAConversationStoresTheRawMessageAndItsAttachments() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        let raw = Data("""
        From: Bob <bob@example.test>\r
        To: alice@example.test\r
        Subject: Report\r
        Message-ID: <report1@example.test>\r
        MIME-Version: 1.0\r
        Content-Type: multipart/mixed; boundary=XX\r
        \r
        --XX\r
        Content-Type: text/plain; charset=utf-8\r
        \r
        See the attachment.\r
        --XX\r
        Content-Type: text/plain; name="note.txt"\r
        Content-Disposition: attachment; filename="note.txt"\r
        Content-Transfer-Encoding: base64\r
        \r
        aGVsbG8=\r
        --XX--\r

        """.utf8)
        let id = env.gmail.addMessage(thread: "c01", subject: "Report", rawOverride: raw)
        await env.cycle()
        #expect(try await env.store.body(accountID: env.id, messageID: id, format: .full) == nil)
        try await env.sync.loadFullThread(id: "c01")
        #expect(try await env.store.body(accountID: env.id, messageID: id, format: .full) == raw)
        let attachments = try #require(try await env.store.message(accountID: env.id, id: id)).attachments
        #expect(attachments.count == 1)
        #expect(attachments.first?.filename == "note.txt")
        let bytes = try await env.sync.attachmentBytes(messageID: id, partID: try #require(attachments.first).partID)
        #expect(String(bytes: bytes, encoding: .utf8) == "hello")
        #expect(try await env.sync.rawMessage(messageID: id) == raw)
    }

    // MARK: Drafts and sending

    @Test func aDraftIsAppendedToDraftsAndReplacedOnEdit() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        env.seed(1)
        await env.cycle()
        var draft = Draft(accountID: env.id, subject: "Plans", to: [EmailAddress(name: nil, email: "bob@example.test")], bodyHTML: "<p>First version</p>")
        try await env.sync.saveDraft(draft)
        await env.cycle()
        #expect(env.gmail.count(in: FakeGmail.drafts) == 1)
        draft.bodyHTML = "<p>Second version</p>"
        draft.remoteID = try await env.store.draft(accountID: env.id, id: draft.id)?.remoteID
        try await env.sync.saveDraft(draft)
        await env.cycle()
        #expect(env.gmail.count(in: FakeGmail.drafts) == 1)
        try await env.sync.discardDraft(id: draft.id)
        await env.cycle()
        #expect(env.gmail.count(in: FakeGmail.drafts) == 0)
    }

    @Test func sendGoesOverSMTPWithoutBccAndTheDraftGoesAway() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        env.seed(1)
        await env.cycle()
        var message = OutgoingMessage(from: GNMime.Mailbox(name: "Alice Test", address: env.account.email))
        message.to = [GNMime.Mailbox("bob@example.test")]
        message.bcc = [GNMime.Mailbox("carol@example.test")]
        message.subject = "Hi"
        message.html = "<p>Hello there</p>"
        let queued = try await env.sync.send(message, undoDelay: 0)
        env.clock.advance(1)
        await env.cycle()
        let sent = env.gmail.sentMessages
        #expect(sent.count == 1)
        #expect(Set(sent[0].recipients) == ["bob@example.test", "carol@example.test"])
        #expect(String(bytes: sent[0].data, encoding: .utf8)?.contains("carol@example.test") == false)
        #expect(try await env.store.send(id: queued.id)?.state == .sent)
    }

    // MARK: Search and failures

    @Test func remoteSearchFindsMessagesTheStoreDoesNotHaveYet() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        env.seed(120)
        let old = env.gmail.addMessage(thread: "d01", ageSeconds: 100_000, labels: [], subject: "Quarterly zebra report")
        await env.cycle()
        let hits = try await env.sync.searchRemote(query: "zebra", limit: 10)
        #expect(hits.map(\.messageID) == [old])
    }

    @Test func aRefusedPasswordIsLoginExpired() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        env.seed(1)
        env.gmail.setFailure(IMAPError.authenticationFailed("rejected"))
        await env.cycle()
        #expect(await env.log.wait { events in
            events.contains { if case .status(.loginExpired) = $0.kind { true } else { false } }
        })
    }
}
