import Foundation
import GNCore
import GNImap
import GNMime
import GNSearch
import GNStore
import os

extension AccountSync {
    // MARK: Entry point

    func syncMail() async throws {
        guard try await store.account(id: accountID) != nil else { throw SyncError.accountNotFound }
        try await refreshLabels()
        if let state = try await store.mailboxSyncState(accountID: accountID, mailbox: names.allMail) {
            try await incrementalSync(state)
        } else {
            try await initialSync()
        }
        startBackfill()
    }

    // MARK: Labels

    /// LIST (SPECIAL-USE): the special mailboxes' names and the account's labels. Written only when it differs from the store.
    func refreshLabels() async throws {
        let entries = try await server.listMailboxes()
        names = MailboxNames(entries)
        let special: Set<String> = ["\\All", "\\Drafts", "\\Sent", "\\Trash", "\\Junk", "\\Flagged", "\\Important"]
        var labels = LabelMapping.systemLabels.map { entry in
            Label(id: entry.id, accountID: accountID, name: entry.name, kind: .system)
        }
        for entry in entries
        where !entry.has("\\Noselect") && !entry.has("\\NonExistent") && entry.name != "INBOX" && !entry.name.hasPrefix("[Gmail]")
            && !special.contains(where: entry.has) {
            labels.append(Label(id: entry.name, accountID: accountID, name: entry.name, kind: .user))
        }
        lastLabelSync = clock.now()
        let local = try await store.labels(accountID: accountID)
        guard Set(labels) != Set(local) else { return }
        try await store.replaceLabels(accountID: accountID, labels: labels)
        emit(.labelsChanged)
    }

    // MARK: First sync

    /// Connects the account to its mailbox: the newest 100 Inbox headers first (what the user sees), then Trash and Spam; the All Mail
    /// backfill continues in the background (`startBackfill`).
    private func initialSync() async throws {
        let status = try await server.select(names.allMail)
        allMailCount = status.exists
        var state = MailboxSyncState(
            accountID: accountID, mailbox: names.allMail, uidValidity: status.uidValidity, uidNext: status.uidNext,
            highestModSeq: status.highestModSeq, backfillLowUID: nil, updatedAt: clock.now()
        )
        let started = clock.now()
        let inbox = try await server.search(mailbox: names.allMail, gmRaw: "in:inbox")
        let newest = Array(inbox.suffix(config.firstPaintCount))
        if !newest.isEmpty {
            let records = try await server.fetchHeaders(mailbox: names.allMail, uidSets: IMAPUIDSet.chunks(of: newest, size: config.backfillBatch))
            let summary = try await ingest(records, inAllMail: true)
            emit(.threadsChanged(Array(summary.threadIDs)))
        }
        try await store.setMailboxSyncState(state)
        let seconds = clock.now().timeIntervalSince(started)
        GNLog.sync.info("first paint messages=\(newest.count, privacy: .public) seconds=\(seconds, privacy: .public)")
        heartbeat.beat()
        try await syncBins(force: true)
        state.updatedAt = clock.now()
        lastSweep = clock.now()
    }

    // MARK: Incremental

    private func incrementalSync(_ stored: MailboxSyncState) async throws {
        var state = stored
        let status = try await server.select(names.allMail)
        allMailCount = status.exists
        if let validity = status.uidValidity, let old = state.uidValidity, validity != old {
            // Every stored UID is stale. Messages are keyed by their Gmail id, so a fresh sync re-links them; the sweep removes the rest.
            GNLog.sync.notice("uidvalidity changed: resync")
            try await store.removeMailboxSyncState(accountID: accountID, mailbox: names.allMail)
            for bin in [names.trash, names.spam] { try await store.removeMailboxSyncState(accountID: accountID, mailbox: bin) }
            sweepRequested = true
            try await initialSync()
            return
        }
        var changed = Set<String>()
        var arrived: [(record: MessageHeaderRecord, uid: UInt32)] = []
        var inserted: [String] = []

        if let next = status.uidNext, next > (state.uidNext ?? 0) {
            revealCycle()
            let from = state.uidNext ?? 1
            let fetched = try await server.fetchHeaders(mailbox: names.allMail, uidSets: ["\(from):*"]).filter { ($0.uid ?? 0) >= from }
            let summary = try await ingest(fetched, inAllMail: true)
            changed.formUnion(summary.threadIDs)
            inserted = summary.insertedMessageIDs
            let fresh = Set(summary.insertedMessageIDs)
            for data in fetched {
                guard let record = HeaderMapping.record(from: data, inAllMail: true), fresh.contains(record.messageID), let uid = data.uid else { continue }
                arrived.append((record, uid))
            }
            state.uidNext = next
        }

        if let modSeq = status.highestModSeq {
            if let old = state.highestModSeq, modSeq > old {
                revealCycle()
                changed.formUnion(try await applyChanges(since: old))
            }
            state.highestModSeq = modSeq
        }

        let now = clock.now()
        let sweepDue = sweepRequested || lastSweep.map { now.timeIntervalSince($0) >= config.sweepInterval } ?? true
        try await syncBins(force: sweepDue)
        if sweepDue {
            if try await sweepExpunged(existing: status.exists) { revealCycle(); emit(.threadsChanged([])) }
            lastSweep = clock.now()
            sweepRequested = false
        }

        state.updatedAt = clock.now()
        try await store.setMailboxSyncState(state)
        if !changed.isEmpty {
            revealCycle()
            emit(.threadsChanged(changed.sorted()))
        }
        if !inserted.isEmpty {
            try await wakeSnoozesForNewMail(Set(inserted))
            await announceNewMail(arrived)
        }
    }

    /// Flags and labels that changed since `modSeq`: the store takes the server's word, then the user's queued actions go back on top.
    private func applyChanges(since modSeq: UInt64) async throws -> Set<String> {
        let records = try await server.fetchChanges(mailbox: names.allMail, since: modSeq)
        var labelsByUID: [UInt32: [String]] = [:]
        for record in records {
            guard let uid = record.uid, record.flags != nil || record.labels != nil else { continue }
            labelsByUID[uid] = LabelMapping.labelIDs(labels: record.labels ?? [], flags: record.flags ?? [])
        }
        guard !labelsByUID.isEmpty else { return [] }
        let changes = try await store.setLabels(accountID: accountID, labelsByUID: labelsByUID)
        let ids = Set(changes.map(\.messageID))
        try await reapplyPendingOperations(touching: ids)
        var threads = Set<String>()
        for id in ids {
            if let message = try await store.message(accountID: accountID, id: id) { threads.insert(message.threadID) }
        }
        return threads
    }

    /// Messages the server no longer has in All Mail leave the store.
    private func sweepExpunged(existing: Int) async throws -> Bool {
        let remote = Set(try await server.uids(mailbox: names.allMail))
        // An empty answer for a mailbox that has messages is a glitch, not a mass delete.
        guard !(remote.isEmpty && existing > 0) else { return false }
        let local = try await store.allMailUIDs(accountID: accountID)
        let gone = Set(local).subtracting(remote)
        guard !gone.isEmpty else { return false }
        let deleted = try await store.deleteMessages(accountID: accountID, allmailUIDs: gone)
        GNLog.sync.info("sweep deleted=\(deleted, privacy: .public)")
        return deleted > 0
    }

    // MARK: Trash and Spam

    /// Trash and Spam are not in All Mail: each is diffed by Gmail message id (they are small) whenever its UIDNEXT moved, or on `force`.
    func syncBins(force: Bool) async throws {
        var changed = Set<String>()
        for (label, mailbox) in [(SystemLabel.trash, names.trash), (SystemLabel.spam, names.spam)] {
            let status = try await server.select(mailbox)
            let state = try await store.mailboxSyncState(accountID: accountID, mailbox: mailbox)
            let moved = state == nil || state?.uidNext != status.uidNext || state?.uidValidity != status.uidValidity
            guard moved || force else { continue }
            let identities = try await server.fetchIdentities(mailbox: mailbox)
            var serverIDs: [String: UInt32] = [:]
            for item in identities { if let id = item.gmMsgIDHex, let uid = item.uid { serverIDs[id] = uid } }
            let known = Set(try await store.messageIDs(accountID: accountID, labelID: label))
            let removed = known.subtracting(serverIDs.keys)
            if !removed.isEmpty {
                let withUID = try await store.allMailUIDs(accountID: accountID, messageIDs: Array(removed))
                for id in removed {
                    if let message = try await store.message(accountID: accountID, id: id) { changed.insert(message.threadID) }
                }
                if !withUID.isEmpty { _ = try await store.modifyLabels(accountID: accountID, messageIDs: Array(withUID.keys), add: [], remove: [label]) }
                let orphans = removed.subtracting(withUID.keys)
                if !orphans.isEmpty { try await store.deleteMessages(accountID: accountID, messageIDs: Array(orphans)) }
            }
            let added = serverIDs.filter { !known.contains($0.key) }.map(\.value).sorted()
            if !added.isEmpty {
                let records = try await server.fetchHeaders(mailbox: mailbox, uidSets: IMAPUIDSet.chunks(of: added, size: config.backfillBatch))
                let summary = try await ingest(records, inAllMail: false, binLabel: label)
                changed.formUnion(summary.threadIDs)
            }
            try await store.setMailboxSyncState(MailboxSyncState(
                accountID: accountID, mailbox: mailbox, uidValidity: status.uidValidity, uidNext: status.uidNext,
                highestModSeq: status.highestModSeq, updatedAt: clock.now()
            ))
            heartbeat.beat()
        }
        if !changed.isEmpty {
            revealCycle()
            emit(.threadsChanged(changed.sorted()))
        }
    }

    // MARK: Ingest

    /// Maps fetched headers to records and stores them; the user's queued actions go back on top of the server's labels.
    @discardableResult
    func ingest(_ data: [IMAPFetchData], inAllMail: Bool, binLabel: String? = nil) async throws -> HeaderUpsertSummary {
        let records = data.compactMap { HeaderMapping.record(from: $0, inAllMail: inAllMail, binLabel: binLabel) }
        guard !records.isEmpty else { return HeaderUpsertSummary(insertedMessageIDs: [], updatedCount: 0, threadIDs: []) }
        let summary = try await store.upsertHeaders(accountID: accountID, records: records)
        try await reapplyPendingOperations(touching: Set(records.map(\.messageID)))
        heartbeat.beat()
        return summary
    }

    /// A refetched message carries the server's labels, which do not include the user's queued actions yet: put them back.
    func reapplyPendingOperations(touching messageIDs: Set<String>? = nil) async throws {
        for operation in try await store.pendingOperations(accountID: accountID) {
            for change in operation.changes where messageIDs?.contains(change.messageID) ?? true {
                _ = try await store.modifyLabels(accountID: accountID, messageIDs: [change.messageID], add: change.add, remove: change.remove)
            }
        }
    }

    // MARK: New mail

    /// A notification (and login-code detection) for each new unread Inbox message: the start of each is read, so the text is there.
    private func announceNewMail(_ arrived: [(record: MessageHeaderRecord, uid: UInt32)]) async {
        let fresh = arrived.filter { $0.record.labelIDs.contains(SystemLabel.inbox) && $0.record.labelIDs.contains(SystemLabel.unread) }
            .prefix(config.prefetch.newMailFullLimit)
        guard !fresh.isEmpty else { return }
        var texts: [UInt32: Data] = [:]
        do {
            texts = try await server.fetchMessages(mailbox: names.allMail, uids: fresh.map(\.uid), prefix: config.codePrefixBytes)
        } catch {
            GNLog.sync.error("new mail text failed: \(logText(error), privacy: .public)")
        }
        var messages: [NewMessage] = []
        var snippets: [String: String] = [:]
        for item in fresh {
            let record = item.record
            var snippet = ""
            var text = ""
            if let data = texts[item.uid], let content = try? MessageReader.parseRaw([UInt8](data)) {
                text = String(content.plainText.prefix(4_000))
                snippet = Self.snippet(from: text)
                if !snippet.isEmpty { snippets[record.messageID] = snippet }
                if data.count < config.codePrefixBytes { try? await storeBody(messageID: record.messageID, raw: data) }
            }
            messages.append(NewMessage(
                messageID: record.messageID, threadID: record.threadID, senderName: record.from?.name, senderEmail: record.from?.email,
                subject: record.subject, snippet: snippet, bodyText: text, receivedAt: record.internalDate
            ))
        }
        try? await store.updateSnippets(accountID: accountID, snippets: snippets)
        emit(.threadsChanged(Set(messages.map(\.threadID)).sorted()))
        emit(.newMessages(messages))
        await downloadArrivals(fresh.map(\.record))
    }

    /// The prefix read above only stores messages smaller than it. The rest get their full body now, ahead of the user's click: up to
    /// `newMailFullLimit` messages (the caller's cut), none bigger than `newMailFullMaxBytes`. Foreground priority on the gate; the
    /// threads are announced again (`.threadsChanged`) when their bodies land, so the reader can prebuild them.
    private func downloadArrivals(_ records: [MessageHeaderRecord]) async {
        var wanted: [String] = []
        var threads: [String: String] = [:]
        for record in records where record.sizeEstimate <= config.prefetch.newMailFullMaxBytes {
            guard (try? await store.body(accountID: accountID, messageID: record.messageID, format: .full)) == nil else { continue }
            wanted.append(record.messageID)
            threads[record.messageID] = record.threadID
        }
        guard !wanted.isEmpty else { return }
        do {
            let stored = try await GatePriority.$current.withValue(.foreground) { try await downloadBodies(messageIDs: wanted) }
            let changed = Set(stored.compactMap { threads[$0] })
            if !changed.isEmpty { emit(.threadsChanged(changed.sorted())) }
        } catch {
            GNLog.sync.error("new mail full body failed: \(logText(error), privacy: .public)")
        }
    }

    /// The first 200 characters of a message's text, on one line.
    static func snippet(from text: String) -> String {
        let collapsed = text.split(whereSeparator: { $0.isWhitespace || $0.isNewline }).joined(separator: " ")
        return String(collapsed.prefix(200))
    }

    // MARK: Backfill

    func startBackfill() {
        guard config.backfillEnabled, backfillTask == nil, !Task.isCancelled else { return }
        backfillTask = Task { [weak self] in
            await self?.runBackfill()
            await self?.backfillEnded()
        }
    }

    private func backfillEnded() {
        backfillTask = nil
    }

    /// All Mail headers newest to oldest, in UID ranges, several FETCH commands pipelined per step. `backfill_low_uid` makes it resumable.
    private func runBackfill() async {
        guard var state = try? await store.mailboxSyncState(accountID: accountID, mailbox: names.allMail), let uidNext = state.uidNext else { return }
        if let low = state.backfillLowUID, low <= 1 { return }
        var upper = Int(state.backfillLowUID ?? uidNext) - 1
        guard upper >= 1 else { return }
        var done = (try? await store.allMailUIDs(accountID: accountID).count) ?? 0
        let total = max(allMailCount, done)
        let started = clock.now()
        GNLog.sync.info("backfill start total=\(total, privacy: .public) from=\(upper, privacy: .public)")
        while upper >= 1, !Task.isCancelled {
            var sets: [String] = []
            var cursor = upper
            while sets.count < config.backfillWindows, cursor >= 1 {
                let lower = max(1, cursor - config.backfillBatch + 1)
                sets.append("\(lower):\(cursor)")
                cursor = lower - 1
            }
            do {
                // One window per gate hold (at most `backfillBatch` headers): a foreground request waits behind one small step at most.
                var summary = HeaderUpsertSummary(insertedMessageIDs: [], updatedCount: 0, threadIDs: [])
                for set in sets {
                    let records = try await server.fetchHeaders(mailbox: names.allMail, uidSets: [set])
                    let part = try await ingest(records, inAllMail: true)
                    summary.insertedMessageIDs += part.insertedMessageIDs
                    summary.updatedCount += part.updatedCount
                    summary.threadIDs.formUnion(part.threadIDs)
                    if Task.isCancelled { return }
                }
                done += summary.insertedMessageIDs.count
                upper = cursor
                state.backfillLowUID = UInt32(cursor + 1)
                try await store.setMailboxSyncState(state)
                emit(.progress(done: min(done, total), total: total))
                if !summary.threadIDs.isEmpty { emit(.threadsChanged(Array(summary.threadIDs))) }
            } catch {
                if Task.isCancelled { return }
                GNLog.sync.error("backfill stopped: \(logText(error), privacy: .public)")
                emit(.progress(done: total, total: total))
                if case .loginExpired = SyncFailure(error) { setStatus(.loginExpired) }
                return
            }
            // A foreground request already queued on the gate goes first (see `GatePriority`); pause only while the user is waiting
            // on the connection, so an idle backfill runs at full speed.
            if foregroundBusy > 0 { try? await clock.sleep(0.05) }
        }
        emit(.progress(done: total, total: total))
        let seconds = clock.now().timeIntervalSince(started)
        GNLog.sync.info("backfill done messages=\(done, privacy: .public) seconds=\(seconds, privacy: .public)")
    }

    // MARK: IDLE

    func startIdle() {
        guard idleTask == nil, config.idleEnabled, !Task.isCancelled else { return }
        idleTask = Task { [weak self] in
            await self?.runIdle()
            await self?.idleEnded()
        }
    }

    private func idleEnded() {
        idleTask = nil
    }

    /// IDLE on the Inbox: any EXISTS, EXPUNGE or FETCH starts a (quiet) cycle. A dropped connection is reopened with a growing wait; a
    /// refused password ends it (the cycle reports it).
    private func runIdle() async {
        var failures = 0
        while !Task.isCancelled {
            do {
                let stream = try await server.idle(mailbox: names.inbox)
                for try await event in stream {
                    failures = 0
                    switch event {
                    case .exists, .expunge, .fetch: idleChanged()
                    case .recent: break
                    }
                }
                try? await clock.sleep(1)
            } catch {
                if Task.isCancelled { return }
                if case .loginExpired = SyncFailure(error) { return }
                failures += 1
                try? await clock.sleep(backoff(2, 60, failures))
            }
        }
    }

    // MARK: Bodies

    /// Where a message can be read from the server: its All Mail UID, or, for one that sits in Trash or Spam, its UID there.
    struct Location {
        var messageID: String
        var mailbox: String
        var uid: UInt32
    }

    func locate(_ messageIDs: [String]) async throws -> [Location] {
        let known = try await store.allMailUIDs(accountID: accountID, messageIDs: messageIDs)
        var found = messageIDs.compactMap { id in known[id].map { Location(messageID: id, mailbox: names.allMail, uid: $0) } }
        // A message with an All Mail UID never costs a Trash or Spam search. The rest (Trash and Spam are small) are looked up with one
        // identity listing per bin, not one search per message.
        var pending = Set(messageIDs.filter { known[$0] == nil })
        for bin in [names.trash, names.spam] where !pending.isEmpty {
            for item in try await server.fetchIdentities(mailbox: bin) {
                guard let hex = item.gmMsgIDHex, let uid = item.uid, pending.remove(hex) != nil else { continue }
                found.append(Location(messageID: hex, mailbox: bin, uid: uid))
            }
        }
        return found
    }

    /// Downloads the full messages and stores them. Returns the ids stored.
    @discardableResult
    func downloadBodies(messageIDs: [String]) async throws -> [String] {
        guard !messageIDs.isEmpty else { return [] }
        var stored: [String] = []
        let locations = try await locate(messageIDs)
        for (mailbox, group) in Dictionary(grouping: locations, by: \.mailbox) {
            let bodies = try await server.fetchMessages(mailbox: mailbox, uids: group.map(\.uid), prefix: nil)
            for location in group {
                guard let data = bodies[location.uid] else { continue }
                try await storeBody(messageID: location.messageID, raw: data)
                stored.append(location.messageID)
                heartbeat.beat()
            }
        }
        return stored
    }

    /// Stores a message's bytes, its attachment list, its text for search and (when it has none yet) its snippet.
    func storeBody(messageID: String, raw: Data) async throws {
        try await store.storeBody(accountID: accountID, messageID: messageID, format: .full, data: raw, fetchedAt: clock.now())
        guard let content = try? MessageReader.parseRaw([UInt8](raw)) else { return }
        let attachments = content.attachments.map { item in
            GNCore.Attachment(
                partID: item.partID, filename: item.filename ?? "", mimeType: item.contentType, size: item.size,
                contentID: item.contentID, isInline: item.disposition == .inline
            )
        }
        try await store.setAttachments(accountID: accountID, messageID: messageID, attachments: attachments)
        let text = content.plainText
        if !text.isEmpty {
            try await store.indexBodyText(accountID: accountID, messageID: messageID, text: text)
            if let message = try await store.message(accountID: accountID, id: messageID), message.snippet.isEmpty {
                try await store.updateSnippets(accountID: accountID, snippets: [messageID: Self.snippet(from: text)])
            }
        }
    }

    /// Makes sure the bodies of a conversation are stored (the reader needs them): the list only has headers. Runs ahead of the prefetch.
    public func loadFullThread(id: String) async throws {
        let messages = try await store.messages(accountID: accountID, threadID: id)
        var missing: [Message] = []
        for message in messages where try await store.body(accountID: accountID, messageID: message.id, format: .full) == nil {
            missing.append(message)
        }
        guard !missing.isEmpty else { return }
        foregroundBusy += 1
        defer { foregroundBusy -= 1 }
        // Newest first: the message the user is looking at arrives alone and is announced at once; the older ones follow in one batch.
        let ordered = missing.sorted { $0.internalDate > $1.internalDate }.map(\.id)
        let newest = Array(ordered.prefix(1))
        let rest = Array(ordered.dropFirst())
        let started = clock.now()
        let tag = GNLog.tag(id)
        GNLog.pages.info("full thread start thread=\(tag, privacy: .public)")
        do {
            try await GatePriority.$current.withValue(.foreground) {
                try await clock.withDeadline(config.threadOpenDeadline) {
                    // Unstructured tasks started by the deadline inherit the foreground priority.
                    let first = try await self.downloadBodies(messageIDs: newest)
                    if !first.isEmpty, !rest.isEmpty { await self.emit(.threadsChanged([id])) }
                    try await self.downloadBodies(messageIDs: rest)
                }
            }
        } catch {
            GNLog.pages.error("full thread failed thread=\(tag, privacy: .public): \(logText(error), privacy: .public)")
            throw error
        }
        let seconds = clock.now().timeIntervalSince(started)
        GNLog.pages.info("full thread done thread=\(tag, privacy: .public) seconds=\(seconds, privacy: .public)")
        emit(.threadsChanged([id]))
    }

    /// The message as the server holds it (RFC 822 source): the stored copy, or downloaded now.
    public func rawMessage(messageID: String) async throws -> Data {
        if let cached = try await store.body(accountID: accountID, messageID: messageID, format: .full) { return cached }
        foregroundBusy += 1
        defer { foregroundBusy -= 1 }
        _ = try await GatePriority.$current.withValue(.foreground) { try await downloadBodies(messageIDs: [messageID]) }
        guard let data = try await store.body(accountID: accountID, messageID: messageID, format: .full) else {
            throw SyncError.invalid("the message is not on the server")
        }
        return data
    }

    /// The bytes of an attachment part (its MIME part path): the cached copy, or cut out of the message and cached.
    public func attachmentBytes(messageID: String, partID: String) async throws -> Data {
        if let cached = try? await store.attachmentData(accountID: accountID, messageID: messageID, partID: partID) { return cached }
        let raw = try await rawMessage(messageID: messageID)
        let bytes = Data(try MessageReader.extractPart([UInt8](raw), partID: partID))
        try? await store.storeAttachmentData(accountID: accountID, messageID: messageID, partID: partID, data: bytes)
        return bytes
    }

    // MARK: Lists

    /// A mailbox or label was opened. Everything the backfill has reached is already local; for a label whose messages are still behind
    /// it, the newest ones are fetched now (`X-GM-RAW`).
    @discardableResult
    public func openMailbox(_ labelID: String) async throws -> MailboxPageResult? {
        guard !openingMailboxes.contains(labelID), try await isBehindBackfill() else { return nil }
        openingMailboxes.insert(labelID)
        foregroundBusy += 1
        defer {
            openingMailboxes.remove(labelID)
            foregroundBusy -= 1
        }
        noteUserActivity()
        return try await GatePriority.$current.withValue(.foreground) { try await fetchLabelPage(labelID, skipping: 0) }
    }

    /// The list ran out of local rows: while the backfill is still running, the next older messages of the label are fetched ahead of it.
    @discardableResult
    public func loadMore(mailbox labelID: String) async throws -> MailboxPageResult {
        guard try await isBehindBackfill() else { return MailboxPageResult(threadIDs: [], hasMore: false) }
        foregroundBusy += 1
        defer { foregroundBusy -= 1 }
        noteUserActivity()
        let have = try await store.messageIDs(accountID: accountID, labelID: labelID == SyntheticMailbox.allMail ? SystemLabel.inbox : labelID).count
        return try await GatePriority.$current.withValue(.foreground) { try await fetchLabelPage(labelID, skipping: have) }
    }

    private func isBehindBackfill() async throws -> Bool {
        guard let state = try await store.mailboxSyncState(accountID: accountID, mailbox: names.allMail) else { return false }
        return (state.backfillLowUID ?? .max) > 1
    }

    private func fetchLabelPage(_ labelID: String, skipping: Int) async throws -> MailboxPageResult {
        let query = labelID == SyntheticMailbox.allMail ? "" : Self.rawQuery(forLabel: labelID)
        let uids = try await server.search(mailbox: names.allMail, gmRaw: query).reversed()
        let page = Array(uids.dropFirst(skipping).prefix(100))
        guard !page.isEmpty else { return MailboxPageResult(threadIDs: [], hasMore: false) }
        let records = try await server.fetchHeaders(mailbox: names.allMail, uidSets: IMAPUIDSet.chunks(of: page.sorted(), size: config.backfillBatch))
        let summary = try await ingest(records, inAllMail: true)
        emit(.threadsChanged(Array(summary.threadIDs)))
        return MailboxPageResult(threadIDs: Array(summary.threadIDs), hasMore: uids.count > skipping + page.count)
    }

    static func rawQuery(forLabel labelID: String) -> String {
        switch labelID {
        case SystemLabel.inbox: "in:inbox"
        case SystemLabel.sent: "in:sent"
        case SystemLabel.draft: "in:drafts"
        case SystemLabel.starred: "is:starred"
        case SystemLabel.important: "is:important"
        case SystemLabel.unread: "is:unread"
        default: "label:\"\(labelID.replacingOccurrences(of: "\"", with: ""))\""
        }
    }

    // MARK: Search

    /// `UID SEARCH X-GM-RAW` on All Mail, answered as header records (newest first).
    public func searchRemote(query: String, limit: Int) async throws -> [MessageHeaderRecord] {
        let uids = try await server.search(mailbox: names.allMail, gmRaw: query)
        let newest = Array(uids.suffix(limit))
        guard !newest.isEmpty else { return [] }
        let data = try await server.fetchHeaders(mailbox: names.allMail, uidSets: IMAPUIDSet.chunks(of: newest, size: config.backfillBatch))
        return data.compactMap { HeaderMapping.record(from: $0, inAllMail: true) }.sorted { $0.internalDate > $1.internalDate }
    }
}

extension AccountSync: RemoteMessageSearching {}

/// Mailboxes that are not one Gmail label.
public enum SyntheticMailbox {
    /// All Mail: every conversation, whatever its labels.
    public static let allMail = "ALL"
}

/// What a page request fetched.
public struct MailboxPageResult: Sendable, Equatable {
    public var threadIDs: [String]
    /// More older messages exist past this page.
    public var hasMore: Bool
}
