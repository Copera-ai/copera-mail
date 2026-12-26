import Foundation

/// How a STORE changes the flags or labels.
public enum IMAPStoreMode: Sendable, Equatable {
    case add
    case remove
    case replace

    var prefix: String {
        switch self {
        case .add: "+"
        case .remove: "-"
        case .replace: ""
        }
    }
}

/// The destination UIDs reported by `[COPYUID]` after a UID MOVE.
public struct IMAPMoveResult: Sendable, Equatable {
    public var uidValidity: UInt32?
    public var sourceUIDs: [UInt32]
    public var destinationUIDs: [UInt32]
}

/// The UID assigned by the server to an appended message (`[APPENDUID]`).
public struct IMAPAppendResult: Sendable, Equatable {
    public var uidValidity: UInt32?
    public var uid: UInt32?
}

/// The counters reported by STATUS.
public struct IMAPMailboxCounts: Sendable, Equatable {
    public var name: String
    public var messages: Int?
    public var recent: Int?
    public var unseen: Int?
    public var uidNext: UInt32?
    public var uidValidity: UInt32?
    public var highestModSeq: UInt64?

    init(name: String) {
        self.name = name
    }
}

/// The state reported by SELECT / EXAMINE.
public struct IMAPMailboxStatus: Sendable, Equatable {
    public var exists = 0
    public var recent = 0
    public var uidValidity: UInt32?
    public var uidNext: UInt32?
    public var highestModSeq: UInt64?
    public var flags: [String] = []
    public var readOnly: Bool

    init(readOnly: Bool) {
        self.readOnly = readOnly
    }

    mutating func apply(_ code: IMAPResponseCode?) {
        switch code {
        case let .uidValidity(value)?: uidValidity = value
        case let .uidNext(value)?: uidNext = value
        case let .highestModSeq(value)?: highestModSeq = value
        case .readOnly?: readOnly = true
        case .readWrite?: readOnly = false
        default: break
        }
    }
}

/// Formatting helpers for IMAP sequence sets.
public enum IMAPUIDSet {
    /// `[1, 2, 3, 7, 9, 10]` becomes `1:3,7,9:10` (sorted, de-duplicated).
    public static func string(for uids: some Sequence<UInt32>) -> String {
        let sorted = Array(Set(uids)).sorted()
        var parts: [String] = []
        var index = 0
        while index < sorted.count {
            var end = index
            while end + 1 < sorted.count, sorted[end + 1] == sorted[end] + 1 { end += 1 }
            parts.append(end > index ? "\(sorted[index]):\(sorted[end])" : "\(sorted[index])")
            index = end + 1
        }
        return parts.joined(separator: ",")
    }

    /// Splits a sorted UID list into sets of at most `size` UIDs, for pipelined UID FETCH.
    public static func chunks(of uids: [UInt32], size: Int) -> [String] {
        guard size > 0 else { return [] }
        return stride(from: 0, to: uids.count, by: size).map { string(for: uids[$0..<min($0 + size, uids.count)]) }
    }

    static func isValid(_ set: String) -> Bool {
        !set.isEmpty && set.utf8.allSatisfy { ($0 >= 0x30 && $0 <= 0x39) || $0 == 0x2C || $0 == 0x3A || $0 == 0x2A }
    }
}

extension IMAPConnection {
    // MARK: Session setup

    public func capability() async throws(IMAPError) -> [String] {
        let result = try await executeChecked(IMAPCommandBuilder("CAPABILITY"))
        for case let .capability(names) in result.untagged {
            capabilities = names
        }
        return capabilities
    }

    /// LOGIN with proper quoting (a literal for non-ASCII). A refusal surfaces as `authenticationFailed`.
    public func login(user: String, password: String) async throws(IMAPError) {
        var command = IMAPCommandBuilder("LOGIN")
        command.appendString(user)
        command.appendString(password)
        let result = try await execute(command)
        switch result.status {
        case .ok:
            if case let .capability(names)? = result.code { capabilities = names }
        case .no, .bad:
            throw .authenticationFailed(result.text)
        default:
            throw .protocolViolation("unexpected LOGIN status")
        }
    }

    public func enable(_ extensionName: String) async throws(IMAPError) {
        _ = try await executeChecked(IMAPCommandBuilder("ENABLE " + extensionName))
    }

    /// LOGIN, then re-read CAPABILITY (the post-login list is the real one), ENABLE CONDSTORE when offered and negotiate
    /// COMPRESS=DEFLATE when advertised. A server that refuses compression just keeps the plain connection.
    public func establishSession(user: String, password: String, compression: Bool = true) async throws(IMAPError) {
        try await login(user: user, password: password)
        _ = try await capability()
        if hasCapability("CONDSTORE"), hasCapability("ENABLE") { try await enable("CONDSTORE") }
        if compression, hasCapability("COMPRESS=DEFLATE") {
            do {
                try await compress()
            } catch {
                guard case .commandFailed = error else { throw error }
                logger.notice("imap compression refused; continuing without it")
            }
        }
    }

    /// COMPRESS DEFLATE (RFC 4978). Everything after the tagged OK is raw deflate in both directions.
    public func compress() async throws(IMAPError) {
        guard !isCompressed else { return }
        guard hasCapability("COMPRESS=DEFLATE") else { throw .protocolViolation("COMPRESS=DEFLATE is not advertised") }
        let result = try await execute(IMAPCommandBuilder("COMPRESS DEFLATE"), exclusive: true, compress: true)
        guard result.status == .ok else { throw .commandFailed(code: result.code, text: result.text) }
    }

    // MARK: Mailboxes

    /// LIST "" "*": every mailbox with its attributes (Gmail includes the SPECIAL-USE ones, for example `\\All`).
    public func listMailboxes() async throws(IMAPError) -> [IMAPListEntry] {
        var command = IMAPCommandBuilder("LIST")
        command.appendString("")
        command.appendString("*")
        let result = try await executeChecked(command)
        return result.untagged.compactMap { if case let .list(entry) = $0 { entry } else { nil } }
    }

    /// SELECT or EXAMINE. With CONDSTORE advertised the command carries `(CONDSTORE)`, so the status includes HIGHESTMODSEQ.
    public func select(_ mailbox: String, readOnly: Bool = false) async throws(IMAPError) -> IMAPMailboxStatus {
        var command = IMAPCommandBuilder(readOnly ? "EXAMINE" : "SELECT")
        command.appendMailbox(mailbox)
        if hasCapability("CONDSTORE") { command.append(" (CONDSTORE)") }
        let result = try await executeChecked(command)
        var status = IMAPMailboxStatus(readOnly: readOnly)
        for response in result.untagged {
            switch response {
            case let .exists(count): status.exists = count
            case let .recent(count): status.recent = count
            case let .flags(flags): status.flags = flags
            case let .status(_, code, _): status.apply(code)
            default: break
            }
        }
        status.apply(result.code)
        return status
    }

    /// STATUS `mailbox` (`items`), for example `["MESSAGES", "UIDNEXT", "UIDVALIDITY", "HIGHESTMODSEQ"]`.
    public func status(_ mailbox: String, items: [String]) async throws(IMAPError) -> IMAPMailboxCounts {
        guard items.allSatisfy(Self.isAtom) else { throw .protocolViolation("invalid STATUS item") }
        var command = IMAPCommandBuilder("STATUS")
        command.appendMailbox(mailbox)
        command.append(" (" + items.joined(separator: " ") + ")")
        let result = try await executeChecked(command)
        for case let .mailboxStatus(counts) in result.untagged { return counts }
        throw .protocolViolation("STATUS answered without data")
    }

    public func noop() async throws(IMAPError) -> [IMAPEvent] {
        let result = try await executeChecked(IMAPCommandBuilder("NOOP"))
        return result.untagged.compactMap(IMAPEvent.init)
    }

    // MARK: Fetch

    /// UID FETCH `set` (`items`) [(CHANGEDSINCE n)]. `items` is the raw item list, for example `UID FLAGS`.
    public func uidFetch(set: String, items: String, changedSince: UInt64? = nil) async throws(IMAPError) -> [IMAPFetchData] {
        guard IMAPUIDSet.isValid(set) else { throw .protocolViolation("invalid UID set") }
        var command = IMAPCommandBuilder("UID FETCH " + set + " (" + items + ")")
        if let changedSince { command.append(" (CHANGEDSINCE \(changedSince))") }
        let result = try await executeChecked(command)
        return result.untagged.compactMap { if case let .fetch(data) = $0 { data } else { nil } }
    }

    /// FETCH by message sequence numbers (`set` such as `43501:44000`); useful for "the newest N" without a SEARCH.
    public func fetch(sequenceSet set: String, items: String) async throws(IMAPError) -> [IMAPFetchData] {
        guard IMAPUIDSet.isValid(set) else { throw .protocolViolation("invalid sequence set") }
        let result = try await executeChecked(IMAPCommandBuilder("FETCH " + set + " (" + items + ")"))
        return result.untagged.compactMap { if case let .fetch(data) = $0 { data } else { nil } }
    }

    /// Sends one UID FETCH per entry of `sets` with up to `window` of them in flight at once (all share the server's latency)
    /// and yields the decoded records as they arrive, in order. The stream fails with the first command that fails.
    public func uidFetchStream(
        sets: [String], items: String, changedSince: UInt64? = nil, window: Int = 8
    ) -> AsyncThrowingStream<IMAPFetchData, any Error> {
        startBatch(prefix: "UID FETCH ", sets: sets, items: items, changedSince: changedSince, window: window)
    }

    /// Same as `uidFetchStream` for message sequence numbers (`43501:44000`).
    public func fetchStream(sequenceSets sets: [String], items: String, window: Int = 8) -> AsyncThrowingStream<IMAPFetchData, any Error> {
        startBatch(prefix: "FETCH ", sets: sets, items: items, changedSince: nil, window: window)
    }

    private func startBatch(
        prefix: String, sets: [String], items: String, changedSince: UInt64?, window: Int
    ) -> AsyncThrowingStream<IMAPFetchData, any Error> {
        let (stream, sink) = AsyncThrowingStream<IMAPFetchData, any Error>.makeStream()
        guard !sets.isEmpty else {
            sink.finish()
            return stream
        }
        guard sets.allSatisfy(IMAPUIDSet.isValid) else {
            sink.finish(throwing: IMAPError.protocolViolation("invalid set"))
            return stream
        }
        batchCounter += 1
        let id = batchCounter
        batches[id] = Batch(prefix: prefix, items: items, sets: sets, changedSince: changedSince, window: max(1, window), sink: sink)
        sink.onTermination = { [weak self] _ in
            Task { await self?.cancelBatch(id) }
        }
        Task { await self.beginBatch(id) }
        return stream
    }

    // MARK: Search

    /// UID SEARCH with raw criteria (`ALL`, `UID 100:*`, `SINCE 1-Jan-2026`).
    public func uidSearch(_ criteria: String) async throws(IMAPError) -> [UInt32] {
        try await search(IMAPCommandBuilder("UID SEARCH " + criteria))
    }

    /// `UID SEARCH RETURN (ALL) criteria` (ESEARCH): the answer is a compact set instead of a long list.
    public func uidSearchAll(_ criteria: String = "ALL") async throws(IMAPError) -> [UInt32] {
        try await search(IMAPCommandBuilder("UID SEARCH RETURN (ALL) " + criteria))
    }

    /// UID SEARCH X-GM-RAW with the query sent as a UTF-8 literal when it is not plain ASCII.
    public func uidSearch(gmRaw query: String) async throws(IMAPError) -> [UInt32] {
        var command = IMAPCommandBuilder("UID SEARCH X-GM-RAW")
        command.appendString(query)
        return try await search(command)
    }

    private func search(_ command: IMAPCommandBuilder) async throws(IMAPError) -> [UInt32] {
        let result = try await executeChecked(command)
        var uids: [UInt32] = []
        for response in result.untagged {
            switch response {
            case let .search(numbers): uids.append(contentsOf: numbers)
            case let .esearch(entry): uids.append(contentsOf: entry.all)
            default: break
            }
        }
        return uids
    }

    // MARK: Writes

    /// UID STORE `set` (+|-)FLAGS[.SILENT] (`flags`). Returns the FETCH records the server sent (none when `silent`).
    @discardableResult
    public func uidStore(
        set: String, mode: IMAPStoreMode, flags: [String], silent: Bool = true
    ) async throws(IMAPError) -> [IMAPFetchData] {
        guard flags.allSatisfy(Self.isFlag) else { throw .protocolViolation("invalid flag") }
        var command = try storeCommand(set: set, item: mode.prefix + "FLAGS" + (silent ? ".SILENT" : ""))
        command.append(" (" + flags.joined(separator: " ") + ")")
        return try await storeResult(command)
    }

    /// UID STORE `set` (+|-)X-GM-LABELS[.SILENT] (`labels`). System labels keep their backslash (`\\Inbox`); other names are
    /// encoded as modified UTF-7 and quoted.
    @discardableResult
    public func uidStoreLabels(
        set: String, mode: IMAPStoreMode, labels: [String], silent: Bool = true
    ) async throws(IMAPError) -> [IMAPFetchData] {
        var command = try storeCommand(set: set, item: mode.prefix + "X-GM-LABELS" + (silent ? ".SILENT" : ""))
        command.append(" (")
        for (index, label) in labels.enumerated() {
            if index > 0 { command.append(" ") }
            command.appendLabel(label)
        }
        command.append(")")
        return try await storeResult(command)
    }

    private func storeCommand(set: String, item: String) throws(IMAPError) -> IMAPCommandBuilder {
        guard IMAPUIDSet.isValid(set) else { throw .protocolViolation("invalid UID set") }
        return IMAPCommandBuilder("UID STORE " + set + " " + item)
    }

    private func storeResult(_ command: IMAPCommandBuilder) async throws(IMAPError) -> [IMAPFetchData] {
        let result = try await executeChecked(command)
        return result.untagged.compactMap { if case let .fetch(data) = $0 { data } else { nil } }
    }

    /// UID MOVE `set` `mailbox` (RFC 6851). Needs the MOVE capability.
    public func uidMove(set: String, to mailbox: String) async throws(IMAPError) -> IMAPMoveResult {
        guard IMAPUIDSet.isValid(set) else { throw .protocolViolation("invalid UID set") }
        var command = IMAPCommandBuilder("UID MOVE " + set)
        command.appendMailbox(mailbox)
        let result = try await executeChecked(command)
        var codes = [result.code]
        codes.append(contentsOf: result.untagged.compactMap { if case let .status(_, code, _) = $0 { code } else { nil } })
        for case let .copyUID(validity, source, destination)? in codes {
            return IMAPMoveResult(uidValidity: validity, sourceUIDs: source, destinationUIDs: destination)
        }
        return IMAPMoveResult(uidValidity: nil, sourceUIDs: [], destinationUIDs: [])
    }

    /// APPEND `message` (raw RFC 5322 bytes, sent as a literal) to `mailbox`, with optional flags and internal date.
    /// Returns the new UID when the server reports `[APPENDUID]` (UIDPLUS).
    public func append(
        to mailbox: String, message: Data, flags: [String] = [], date: Date? = nil
    ) async throws(IMAPError) -> IMAPAppendResult {
        guard flags.allSatisfy(Self.isFlag) else { throw .protocolViolation("invalid flag") }
        var command = IMAPCommandBuilder("APPEND")
        command.appendMailbox(mailbox)
        if !flags.isEmpty { command.append(" (" + flags.joined(separator: " ") + ")") }
        if let date { command.appendString(IMAPDate.format(date)) }
        command.appendLiteral(Array(message))
        let result = try await executeChecked(command)
        if case let .appendUID(validity, uid)? = result.code { return IMAPAppendResult(uidValidity: validity, uid: uid) }
        return IMAPAppendResult(uidValidity: nil, uid: nil)
    }

    /// UID EXPUNGE `set` (UIDPLUS): permanently removes the listed messages that carry `\\Deleted`. Returns the expunged
    /// message sequence numbers in the order the server reported them.
    @discardableResult
    public func uidExpunge(set: String) async throws(IMAPError) -> [Int] {
        guard IMAPUIDSet.isValid(set) else { throw .protocolViolation("invalid UID set") }
        let result = try await executeChecked(IMAPCommandBuilder("UID EXPUNGE " + set))
        return result.untagged.compactMap { if case let .expunge(number) = $0 { number } else { nil } }
    }

    // MARK: Validation

    static func isAtom(_ text: String) -> Bool {
        !text.isEmpty && text.utf8.allSatisfy {
            ($0 >= 0x41 && $0 <= 0x5A) || ($0 >= 0x61 && $0 <= 0x7A) || ($0 >= 0x30 && $0 <= 0x39) || $0 == 0x2D || $0 == 0x2E
        }
    }

    /// A flag is an atom, optionally starting with a backslash (`\\Seen`) or a dollar sign (`$Forwarded`).
    static func isFlag(_ text: String) -> Bool {
        isAtom(text.hasPrefix("\\") || text.hasPrefix("$") ? String(text.dropFirst()) : text)
    }

    // MARK: Batches

    func beginBatch(_ id: Int) async {
        // Wait for any exclusive command (IDLE, COMPRESS) in front of us, then start filling the window.
        do {
            try await admit(exclusive: false)
        } catch {
            finishBatch(id, failing: error)
            return
        }
        pumpBatch(id)
    }

    func pumpBatch(_ id: Int) {
        while let command = nextBatchCommand(id) {
            submit(command, delivery: .batch(id))
        }
        finishBatchIfDone(id)
    }

    private func nextBatchCommand(_ id: Int) -> IMAPCommandBuilder? {
        guard var batch = batches[id], !batch.failed, batch.outstanding < batch.window, batch.nextIndex < batch.sets.count else {
            return nil
        }
        var command = IMAPCommandBuilder(batch.prefix + batch.sets[batch.nextIndex] + " (" + batch.items + ")")
        if let changedSince = batch.changedSince { command.append(" (CHANGEDSINCE \(changedSince))") }
        batch.outstanding += 1
        batch.nextIndex += 1
        batches[id] = batch
        return command
    }

    func batchCompleted(_ id: Int, result: IMAPCommandResult) {
        guard var batch = batches[id] else { return }
        batch.outstanding -= 1
        if result.status != .ok, !batch.failed {
            batch.failed = true
            batch.sink.finish(throwing: IMAPError.commandFailed(code: result.code, text: result.text))
        }
        batches[id] = batch
        if !batch.failed { pumpBatch(id) }
        finishBatchIfDone(id)
    }

    private func finishBatchIfDone(_ id: Int) {
        guard let batch = batches[id], batch.outstanding == 0, batch.failed || batch.nextIndex >= batch.sets.count else { return }
        if !batch.failed { batch.sink.finish() }
        batches[id] = nil
    }

    private func finishBatch(_ id: Int, failing error: IMAPError) {
        guard let batch = batches.removeValue(forKey: id) else { return }
        batch.sink.finish(throwing: error)
    }

    func cancelBatch(_ id: Int) {
        guard var batch = batches[id] else { return }
        batch.failed = true
        batches[id] = batch
        finishBatchIfDone(id)
    }
}
