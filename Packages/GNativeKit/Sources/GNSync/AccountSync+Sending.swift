import Foundation
import GNCore
import GNImap
import GNMime
import GNStore

struct SentRef {
    var id: String
    var threadID: String?
}

extension AccountSync {
    // MARK: Queueing

    /// Queues a message behind an undo window (`undoDelay` seconds). It goes out by itself, also after a restart and after
    /// the Mac comes back online.
    @discardableResult
    public func send(_ message: OutgoingMessage, draftID: String? = nil, threadID: String? = nil, undoDelay: TimeInterval = 5) async throws -> OutboxSend {
        try await enqueue(message, draftID: draftID, threadID: threadID, sendAt: clock.now().addingTimeInterval(max(undoDelay, 0)), scheduled: false)
    }

    /// Queues a message for `date`. The `X-Copera-Mail-Send-At` header marks it, and the schedule row survives restarts.
    @discardableResult
    public func schedule(_ message: OutgoingMessage, draftID: String, threadID: String? = nil, at date: Date) async throws -> OutboxSend {
        guard date > clock.now() else { throw SyncError.invalid("the schedule time has passed") }
        return try await enqueue(message, draftID: draftID, threadID: threadID, sendAt: date, scheduled: true)
    }

    private func enqueue(_ message: OutgoingMessage, draftID: String?, threadID: String?, sendAt: Date, scheduled: Bool) async throws -> OutboxSend {
        let built: BuiltMessage
        do { built = try MessageBuilder.build(message) } catch { throw SyncError.invalid("the message cannot be built") }
        let token = "gn-\(UUID().uuidString.lowercased())"
        var mime = MessageHeaderEditor.setting(built.raw, name: MessageHeaderEditor.sendIDHeader, value: token)
        let draft = draftID ?? "send-\(token)"
        if scheduled {
            mime = MessageHeaderEditor.setting(mime, name: MessageHeaderEditor.sendAtHeader, value: String(Int64(sendAt.timeIntervalSince1970 * 1000)))
        }
        let queued = try await store.enqueue(send: OutboxSend(
            accountID: accountID, draftID: draft, messageIDHeader: built.messageID, token: token, mime: Data(mime),
            threadID: threadID, sendAt: sendAt, createdAt: clock.now(), updatedAt: clock.now()
        ))
        if scheduled {
            try await store.schedule(ScheduledSend(accountID: accountID, draftID: draft, sendAt: sendAt, createdAt: clock.now()))
            try await store.linkScheduled(accountID: accountID, draftID: draft, sendID: queued.id, isLate: false)
        }
        emitSend(queued, .pending(sendAt: sendAt))
        wake()
        return queued
    }

    /// Undo send: only works inside the window. Returns whether the send was cancelled.
    @discardableResult
    public func cancelSend(id: Int64) async throws -> Bool {
        guard let queued = try await store.send(id: id), try await store.cancelSend(id: id, now: clock.now()) else { return false }
        try await store.removeScheduled(accountID: accountID, draftID: queued.draftID)
        emitSend(queued, .cancelled)
        return true
    }

    /// Skips the rest of the window, or reopens a failed send.
    public func sendNow(id: Int64) async throws {
        guard let queued = try await store.send(id: id), queued.accountID == accountID else { return }
        if queued.state == .failed || queued.state == .pending {
            try await store.requeueSend(id: id, sendAt: clock.now(), error: nil, uncertain: queued.isUncertain, refundAttempt: false, now: clock.now())
            wake()
        }
    }

    func emitSend(_ send: OutboxSend, _ phase: SendUpdate.Phase) {
        emit(.send(SendUpdate(sendID: send.id, draftID: send.draftID, phase: phase)))
    }

    // MARK: Delivery

    /// Sends what is due. An unfinished earlier attempt is looked up in Sent first, so a lost answer never sends twice.
    func processDueSends() async {
        guard let due = try? await store.dueSends(now: clock.now()).filter({ $0.accountID == accountID }) else { return }
        for item in due {
            if Task.isCancelled { return }
            await deliver(item)
        }
    }

    private func deliver(_ item: OutboxSend) async {
        do {
            try await store.beginAttempt(sendID: item.id, now: clock.now())
            emitSend(item, .sending)
            if item.isUncertain, let found = try await findSent(item) {
                try await finishSent(item, messageID: found.id, threadID: found.threadID ?? item.threadID ?? found.id)
                return
            }
            guard let account = try await store.account(id: accountID) else { throw SyncError.accountNotFound }
            let recipients = Self.recipients(of: item.mime)
            // Gmail files the copy in Sent by itself. Bcc stays in the envelope, never in the message the recipients get.
            let data = Data(MessageHeaderEditor.removing([UInt8](item.mime), name: "Bcc"))
            try await submitter.send(sender: account.email, recipients: recipients, data: data)
            let sent = await waitForSent(item)
            try await finishSent(item, messageID: sent?.id ?? item.messageIDHeader, threadID: sent?.threadID ?? item.threadID ?? item.messageIDHeader)
        } catch {
            await handleSendFailure(error, item)
        }
    }

    private func handleSendFailure(_ error: any Error, _ item: OutboxSend) async {
        let failure = SyncFailure(error)
        let attempts = item.attempts + 1
        let now = clock.now()
        do {
            switch failure {
            case .offline:
                // Decision 14: offline, the message waits in the queue and goes out on reconnect.
                let retry = now.addingTimeInterval(config.sendBackoff)
                try await store.requeueSend(id: item.id, sendAt: retry, error: nil, uncertain: item.isUncertain, refundAttempt: true, now: now)
                emitSend(item, .waiting(retryAt: retry))
                setStatus(.offline(lastSync: lastSync))
            case .rateLimited:
                let retry = now.addingTimeInterval(config.sendBackoff)
                try await store.requeueSend(id: item.id, sendAt: retry, error: failure.message, uncertain: item.isUncertain, refundAttempt: true, now: now)
                emitSend(item, .waiting(retryAt: retry))
            case .transient where attempts < config.maxSendAttempts:
                // The request may have reached Gmail: the next attempt checks Sent first.
                let retry = now.addingTimeInterval(backoff(config.sendBackoff, 300, attempts))
                try await store.requeueSend(id: item.id, sendAt: retry, error: failure.message, uncertain: true, refundAttempt: false, now: now)
                emitSend(item, .waiting(retryAt: retry))
            case .loginExpired:
                let retry = now.addingTimeInterval(config.sendBackoff)
                try await store.requeueSend(id: item.id, sendAt: retry, error: nil, uncertain: item.isUncertain, refundAttempt: true, now: now)
                emitSend(item, .failed(message: failure.message, retryable: true))
                setStatus(.loginExpired)
            case .transient:
                try await store.markFailed(sendID: item.id, error: failure.message, uncertain: true, now: now)
                emitSend(item, .failed(message: failure.message, retryable: true))
            case .permanent:
                try await store.markFailed(sendID: item.id, error: failure.message, uncertain: false, now: now)
                emitSend(item, .failed(message: failure.message, retryable: false))
            }
        } catch {
            emitSend(item, .failed(message: "the send queue could not be updated", retryable: true))
        }
    }

    private func finishSent(_ item: OutboxSend, messageID: String, threadID: String) async throws {
        try await store.markSent(sendID: item.id, messageID: messageID, threadID: threadID, now: clock.now())
        let scheduled = try await store.scheduledSends(accountID: accountID).first { $0.draftID == item.draftID }
        let late = scheduled.map { clock.now().timeIntervalSince($0.sendAt) > config.lateSendThreshold } ?? false
        if scheduled != nil { try await store.removeScheduled(accountID: accountID, draftID: item.draftID) }
        await dropDraft(item.draftID)
        let recipients = ["To", "Cc", "Bcc"].compactMap { MessageHeaderEditor.value([UInt8](item.mime), name: $0) }
            .flatMap { GNMime.Mailbox.parseList($0) }.map { EmailAddress(name: $0.name, email: $0.address) }
        try? await store.recordSentRecipients(accountID: accountID, recipients: recipients, at: clock.now())
        emitSend(item, .sent(messageID: messageID, threadID: threadID, late: late))
        emit(.threadsChanged([threadID]))
    }

    /// The draft a message was sent from goes away, here and (if it was uploaded) on Gmail.
    private func dropDraft(_ draftID: String) async {
        guard let draft = try? await store.draft(accountID: accountID, id: draftID) else { return }
        if let remote = draft.remoteID, let decimal = HeaderMapping.decimalID(ofHex: remote),
           let uids = try? await server.search(mailbox: names.drafts, criteria: "X-GM-MSGID \(decimal)") {
            try? await server.deleteMessages(mailbox: names.drafts, uids: uids)
        }
        try? await store.deleteDraft(accountID: accountID, id: draftID)
    }

    // MARK: Looking in Sent

    /// The Sent copy Gmail made of a message: Gmail files it a moment after SMTP accepts it, so the search is repeated a few times.
    /// Whatever is found is stored at once, so the conversation shows the sent message without waiting for a cycle.
    private func waitForSent(_ item: OutboxSend) async -> SentRef? {
        for attempt in 0..<4 {
            if attempt > 0 { try? await clock.sleep(1.5) }
            if let found = try? await findSent(item) { return found }
        }
        return nil
    }

    /// Finds an earlier attempt of this send in All Mail by its Message-ID header (`rfc822msgid:`); stores it when found.
    private func findSent(_ item: OutboxSend) async throws -> SentRef? {
        let uids = try await server.search(mailbox: names.allMail, gmRaw: "rfc822msgid:\(item.messageIDHeader)")
        guard let uid = uids.last else { return nil }
        let data = try await server.fetchHeaders(mailbox: names.allMail, uidSets: ["\(uid)"])
        guard let record = data.compactMap({ HeaderMapping.record(from: $0, inAllMail: true) }).first else { return nil }
        _ = try await store.upsertHeaders(accountID: accountID, records: [record])
        return SentRef(id: record.messageID, threadID: record.threadID)
    }

    /// Every To, Cc and Bcc address of a message, for the SMTP envelope.
    static func recipients(of mime: Data) -> [String] {
        ["To", "Cc", "Bcc"].compactMap { MessageHeaderEditor.value([UInt8](mime), name: $0) }
            .flatMap { GNMime.Mailbox.parseList($0) }.map(\.address)
    }
}
