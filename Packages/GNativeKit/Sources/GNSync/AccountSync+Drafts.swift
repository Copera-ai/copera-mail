import Foundation
import GNCore
import GNImap
import GNMime
import GNStore

extension AccountSync {
    // MARK: Local edits

    /// Saves a draft locally (it shows in Drafts at once) and queues its upload.
    public func saveDraft(_ draft: Draft) async throws {
        var stored = draft
        if let existing = try await store.draft(accountID: accountID, id: draft.id) {
            // The caller edits text; the link to the Gmail copy stays.
            stored.remoteID = draft.remoteID ?? existing.remoteID
            stored.messageID = draft.messageID ?? existing.messageID
            stored.threadID = draft.threadID ?? existing.threadID
        }
        stored.accountID = accountID
        stored.isDiscarded = false
        stored.syncState = .dirty
        stored.updatedAt = clock.now()
        try await store.save(draft: stored)
        wake()
    }

    /// Discards a draft: gone from the list now, deleted on Gmail by the next pass.
    public func discardDraft(id: String) async throws {
        guard var draft = try await store.draft(accountID: accountID, id: id) else { return }
        if draft.remoteID == nil {
            try await store.deleteDraft(accountID: accountID, id: id)
        } else {
            draft.isDiscarded = true
            draft.syncState = .dirty
            draft.updatedAt = clock.now()
            try await store.save(draft: draft)
            wake()
        }
    }

    // MARK: Upload

    /// APPEND (and delete the previous copy) for edited drafts, delete for discarded ones.
    func pushDrafts() async throws {
        guard let account = try await store.account(id: accountID) else { return }
        for draft in try await store.draftsNeedingSync(accountID: accountID) {
            do {
                try await push(draft, account: account)
            } catch {
                if case .loginExpired = SyncFailure(error) { throw error }
                if case .offline = SyncFailure(error) { throw error }
            }
        }
    }

    private func push(_ draft: Draft, account: Account) async throws {
        if draft.isDiscarded {
            try await deleteRemoteDraft(draft)
            try await store.deleteDraft(accountID: accountID, id: draft.id)
            return
        }
        if Self.hasNoUserText(draft) {
            try await dropEmptyDraft(draft)
            return
        }
        let raw = try await mime(for: draft, account: account)
        let appended = try await server.append(to: names.drafts, message: raw, flags: ["\\Draft", "\\Seen"], date: clock.now())
        var ids: (message: String, thread: String)?
        if let uid = appended.uid,
           let data = try await server.fetchHeaders(mailbox: names.drafts, uidSets: ["\(uid)"]).first,
           let message = data.gmMsgIDHex, let thread = data.gmThreadIDHex {
            ids = (message, thread)
        }
        // The previous copy goes only after the new one is in: a failure never leaves the draft without a server copy.
        if draft.remoteID != nil, draft.remoteID != ids?.message { try await deleteRemoteDraft(draft) }
        // Edited again while uploading: stay dirty so the newer text goes up next time.
        guard var current = try await store.draft(accountID: accountID, id: draft.id) else { return }
        current.remoteID = ids?.message ?? current.remoteID
        current.messageID = ids?.message ?? current.messageID
        current.threadID = ids?.thread ?? current.threadID
        if current.updatedAt == draft.updatedAt { current.syncState = .synced }
        try await store.save(draft: current)
    }

    /// Deletes the server copy of a draft (its Gmail message id is the draft's remote id).
    private func deleteRemoteDraft(_ draft: Draft) async throws {
        guard let remote = draft.remoteID, let decimal = HeaderMapping.decimalID(ofHex: remote) else { return }
        let uids = try await server.search(mailbox: names.drafts, criteria: "X-GM-MSGID \(decimal)")
        try await server.deleteMessages(mailbox: names.drafts, uids: uids)
    }

    /// A draft with nothing the user wrote: only the quoted original of a reply or forward, or no text, subject or recipient at all.
    static func hasNoUserText(_ draft: Draft) -> Bool {
        let (text, hasQuote) = QuoteDetector.draftText(html: draft.bodyHTML)
        guard text.isEmpty else { return false }
        let hasHeaders = !draft.subject.isEmpty || !draft.to.isEmpty || !draft.cc.isEmpty || !draft.bcc.isEmpty
        return hasQuote || !hasHeaders
    }

    /// An empty draft never reaches Gmail (a reply started and abandoned would leave a "You" message with only the quote in the thread).
    /// One that was saved while it still had text is deleted there, and the local row goes: typing again saves it afresh.
    private func dropEmptyDraft(_ draft: Draft) async throws {
        if draft.remoteID != nil {
            try await deleteRemoteDraft(draft)
            try await removeDraftMessage(draft)
        }
        try await store.deleteDraft(accountID: accountID, id: draft.id)
    }

    private func removeDraftMessage(_ draft: Draft) async throws {
        guard let messageID = draft.messageID else { return }
        try await store.deleteMessages(accountID: accountID, messageIDs: [messageID])
        if let thread = draft.threadID { emit(.threadsChanged([thread])) }
    }

    private func mime(for draft: Draft, account: Account) async throws -> Data {
        var message = OutgoingMessage(from: GNMime.Mailbox(name: account.name, address: account.email))
        message.to = draft.to.map(Self.mailbox)
        message.cc = draft.cc.map(Self.mailbox)
        message.bcc = draft.bcc.map(Self.mailbox)
        message.subject = draft.subject
        message.html = draft.bodyHTML
        var raw = try MessageBuilder.build(message).raw
        // A scheduled draft keeps its time in the server copy, so another Mac (or a reinstall) can see the schedule.
        if let scheduled = try await store.scheduledSends(accountID: accountID).first(where: { $0.draftID == draft.id }) {
            raw = MessageHeaderEditor.setting(raw, name: MessageHeaderEditor.sendAtHeader, value: String(Int64(scheduled.sendAt.timeIntervalSince1970 * 1000)))
        }
        return Data(raw)
    }

    private static func mailbox(_ address: EmailAddress) -> GNMime.Mailbox {
        address.name.map { GNMime.Mailbox(name: $0, address: address.email) } ?? GNMime.Mailbox(address.email)
    }

    // MARK: Download

    /// Brings in drafts made elsewhere and forgets synced drafts that no longer exist on Gmail (sent or deleted on another device).
    func pullDrafts() async throws {
        var remote: [String: UInt32] = [:]
        for item in try await server.fetchIdentities(mailbox: names.drafts) {
            if let id = item.gmMsgIDHex, let uid = item.uid { remote[id] = uid }
        }
        let local = try await store.drafts(accountID: accountID)
        let known = Set(local.compactMap(\.remoteID))
        let fresh = remote.filter { !known.contains($0.key) }
        if !fresh.isEmpty {
            let bodies = try await server.fetchMessages(mailbox: names.drafts, uids: Array(fresh.values), prefix: nil)
            for (id, uid) in fresh {
                guard let data = bodies[uid], let draft = Self.draft(from: data, messageID: id, accountID: accountID, now: clock.now()) else { continue }
                try await store.save(draft: draft)
            }
        }
        for draft in local where draft.syncState == .synced {
            if let id = draft.remoteID, remote[id] == nil { try await store.deleteDraft(accountID: accountID, id: draft.id) }
        }
    }

    private static func draft(from raw: Data, messageID: String, accountID: AccountID, now: Date) -> Draft? {
        guard let content = try? MessageReader.parseRaw([UInt8](raw)) else { return nil }
        func addresses(_ list: [GNMime.Mailbox]) -> [EmailAddress] { list.map { EmailAddress(name: $0.name, email: $0.address) } }
        let html = content.html ?? content.text.map { HTMLText.plainTextToHTML($0) } ?? ""
        return Draft(
            accountID: accountID, remoteID: messageID, messageID: messageID, subject: content.subject,
            to: addresses(content.headers.to), cc: addresses(content.headers.cc), bcc: addresses(content.headers.bcc),
            bodyHTML: html, syncState: .synced, updatedAt: now
        )
    }
}
