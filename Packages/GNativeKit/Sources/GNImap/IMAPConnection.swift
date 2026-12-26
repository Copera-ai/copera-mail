import Foundation
import os

/// What a finished command produced: the tagged status plus every untagged response received meanwhile.
public struct IMAPCommandResult: Sendable, Equatable {
    public var status: IMAPStatus
    public var code: IMAPResponseCode?
    public var text: String
    public var untagged: [IMAPResponse]
}

/// One IMAP connection. Commands run one at a time (tagged, with continuation handling and a timeout); responses are read by a
/// background task and routed here. Never logs command text, so credentials cannot leak.
public actor IMAPConnection {
    private enum Kind {
        case greeting
        case command
        case idle
    }

    private struct Pending {
        let tag: String
        let kind: Kind
        var chunks: [[UInt8]]
        var untagged: [IMAPResponse] = []
        var result: CheckedContinuation<IMAPCommandResult, any Error>?
        var idleReady: CheckedContinuation<Void, any Error>?
        var idleSink: AsyncStream<IMAPEvent>.Continuation?
        var doneSent = false
    }

    private let transport: any IMAPTransport
    private let commandTimeout: Duration
    private let logger = Logger(subsystem: "dev.christiancuri.gnative", category: "imap")

    private var reader = IMAPResponseReader()
    private var readTask: Task<Void, Never>?
    private var idleTimer: Task<Void, Never>?
    private var doneTimer: Task<Void, Never>?
    private var pending: Pending?
    private var waiters: [CheckedContinuation<Void, Never>] = []
    private var busy = false
    private var started = false
    private var earlyGreeting: IMAPCommandResult?
    private var greetingSeen = false
    private var closedError: IMAPError?
    private var tagCounter = 0

    /// Server capabilities seen so far (greeting, LOGIN response code or CAPABILITY command).
    public private(set) var capabilities: [String] = []

    public init(host: String = "imap.gmail.com", port: UInt16 = 993, commandTimeout: Duration = .seconds(30)) {
        self.init(transport: NWTransport(host: host, port: port), commandTimeout: commandTimeout)
    }

    init(transport: any IMAPTransport, commandTimeout: Duration = .seconds(30)) {
        self.transport = transport
        self.commandTimeout = commandTimeout
    }

    // MARK: Lifecycle

    /// Opens the TLS connection and waits for the server greeting.
    public func connect() async throws(IMAPError) {
        guard !started else { throw .protocolViolation("connect called twice") }
        started = true
        let guardTask = Task { [commandTimeout] in
            try? await Task.sleep(for: commandTimeout)
            guard !Task.isCancelled else { return }
            self.failConnection(.timeout)
        }
        defer { guardTask.cancel() }
        do {
            try await transport.start()
        } catch {
            throw closedError ?? error
        }
        startReading()
        let greeting: IMAPCommandResult
        if let early = earlyGreeting {
            greeting = early
        } else {
            greeting = try await suspend(tag: "", kind: .greeting, chunks: [], first: nil)
        }
        guard greeting.status != .bye else { throw .connection("server refused the connection") }
        if case let .capability(names)? = greeting.code { capabilities = names }
    }

    /// Sends LOGOUT (best effort) and closes the connection.
    public func logout() async {
        _ = try? await execute(IMAPCommandBuilder("LOGOUT"))
        close()
    }

    /// Closes the connection immediately.
    public func close() {
        failConnection(.connection("closed"))
    }

    // MARK: Commands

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

    /// LIST "" "*": every mailbox with its attributes (Gmail includes the SPECIAL-USE ones, for example `\\All`).
    public func listMailboxes() async throws(IMAPError) -> [IMAPListEntry] {
        var command = IMAPCommandBuilder("LIST")
        command.appendString("")
        command.appendString("*")
        let result = try await executeChecked(command)
        return result.untagged.compactMap { if case let .list(entry) = $0 { entry } else { nil } }
    }

    public func select(_ mailbox: String, readOnly: Bool = false) async throws(IMAPError) -> IMAPMailboxStatus {
        var command = IMAPCommandBuilder(readOnly ? "EXAMINE" : "SELECT")
        command.appendMailbox(mailbox)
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

    /// UID FETCH `set` (`items`) [(CHANGEDSINCE n)]. `items` is the raw item list, for example `UID FLAGS`.
    public func uidFetch(set: String, items: String, changedSince: UInt64? = nil) async throws(IMAPError) -> [IMAPFetchData] {
        var command = IMAPCommandBuilder("UID FETCH " + set + " (" + items + ")")
        if let changedSince { command.append(" (CHANGEDSINCE \(changedSince))") }
        let result = try await executeChecked(command)
        return result.untagged.compactMap { if case let .fetch(data) = $0 { data } else { nil } }
    }

    /// FETCH by message sequence numbers (`set` such as `43501:44000`); useful for "the newest N" without a SEARCH.
    public func fetch(sequenceSet set: String, items: String) async throws(IMAPError) -> [IMAPFetchData] {
        let result = try await executeChecked(IMAPCommandBuilder("FETCH " + set + " (" + items + ")"))
        return result.untagged.compactMap { if case let .fetch(data) = $0 { data } else { nil } }
    }

    /// UID SEARCH with raw criteria (`ALL`, `UID 100:*`, `SINCE 1-Jan-2026`).
    public func uidSearch(_ criteria: String) async throws(IMAPError) -> [UInt32] {
        try await search(IMAPCommandBuilder("UID SEARCH " + criteria))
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

    // MARK: IDLE

    /// Starts IDLE and returns the stream of unsolicited events (EXISTS, EXPUNGE, FETCH, RECENT). The stream ends after
    /// `stopIdle()`, when `maxDuration` elapses (RFC 2177 asks for a refresh before 29 minutes) or when the connection drops.
    /// While IDLE runs no other command can be sent.
    public func idle(maxDuration: Duration = .seconds(25 * 60)) async throws(IMAPError) -> AsyncStream<IMAPEvent> {
        try await acquire()
        let tag = nextTag()
        let (stream, sink) = AsyncStream<IMAPEvent>.makeStream(bufferingPolicy: .unbounded)
        let timeoutTask = Task { [commandTimeout] in
            try? await Task.sleep(for: commandTimeout)
            guard !Task.isCancelled else { return }
            self.timedOut(tag: tag)
        }
        defer { timeoutTask.cancel() }
        do {
            try await withCheckedThrowingContinuation { (ready: CheckedContinuation<Void, any Error>) in
                pending = Pending(tag: tag, kind: .idle, chunks: [], idleReady: ready, idleSink: sink)
                write(Array("\(tag) IDLE\r\n".utf8))
            }
        } catch {
            release()
            sink.finish()
            throw Self.map(error)
        }
        idleTimer = Task {
            try? await Task.sleep(for: maxDuration)
            guard !Task.isCancelled else { return }
            self.stopIdle(tag: tag)
        }
        sink.onTermination = { [weak self] _ in
            Task { await self?.stopIdle(tag: tag) }
        }
        return stream
    }

    /// Ends the running IDLE (sends DONE). No-op when no IDLE is running.
    public func stopIdle() {
        stopIdle(tag: nil)
    }

    private func stopIdle(tag: String?) {
        guard var current = pending, current.kind == .idle, current.idleReady == nil, !current.doneSent else { return }
        if let tag, current.tag != tag { return }
        current.doneSent = true
        pending = current
        idleTimer?.cancel()
        write(Array("DONE\r\n".utf8))
        let doneTag = current.tag
        doneTimer = Task { [commandTimeout] in
            try? await Task.sleep(for: commandTimeout)
            guard !Task.isCancelled else { return }
            self.timedOut(tag: doneTag)
        }
    }

    // MARK: Execution

    private func executeChecked(_ command: IMAPCommandBuilder) async throws(IMAPError) -> IMAPCommandResult {
        let result = try await execute(command)
        guard result.status == .ok else { throw .commandFailed(code: result.code, text: result.text) }
        return result
    }

    private func execute(_ command: IMAPCommandBuilder) async throws(IMAPError) -> IMAPCommandResult {
        try await acquire()
        defer { release() }
        let tag = nextTag()
        let chunks = command.chunks(tag: tag)
        let timeoutTask = Task { [commandTimeout] in
            try? await Task.sleep(for: commandTimeout)
            guard !Task.isCancelled else { return }
            self.timedOut(tag: tag)
        }
        defer { timeoutTask.cancel() }
        return try await suspend(tag: tag, kind: .command, chunks: Array(chunks.dropFirst()), first: chunks[0])
    }

    private func suspend(tag: String, kind: Kind, chunks: [[UInt8]], first: [UInt8]?) async throws(IMAPError) -> IMAPCommandResult {
        do {
            return try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<IMAPCommandResult, any Error>) in
                pending = Pending(tag: tag, kind: kind, chunks: chunks, result: continuation)
                if let first { write(first) }
            }
        } catch {
            throw Self.map(error)
        }
    }

    private func acquire() async throws(IMAPError) {
        if let closedError { throw closedError }
        if busy {
            await withCheckedContinuation { waiters.append($0) }
        } else {
            busy = true
        }
        if let closedError {
            release()
            throw closedError
        }
    }

    private func release() {
        if waiters.isEmpty {
            busy = false
        } else {
            waiters.removeFirst().resume()
        }
    }

    private func nextTag() -> String {
        tagCounter += 1
        return "G" + String(tagCounter)
    }

    private func write(_ bytes: [UInt8]) {
        Task { [transport] in
            do {
                try await transport.send(bytes)
            } catch {
                self.failConnection(Self.map(error))
            }
        }
    }

    private func timedOut(tag: String) {
        guard pending?.tag == tag else { return }
        logger.error("imap command timed out")
        failConnection(.timeout)
    }

    private static func map(_ error: any Error) -> IMAPError {
        (error as? IMAPError) ?? .connection("\(error)")
    }

    // MARK: Reading

    private func startReading() {
        readTask = Task { [transport] in
            do {
                while !Task.isCancelled {
                    let chunk = try await transport.receive()
                    if chunk.isEmpty {
                        self.failConnection(.connection("the server closed the connection"))
                        return
                    }
                    try self.ingest(chunk)
                }
            } catch {
                self.failConnection(Self.map(error))
            }
        }
    }

    private func ingest(_ chunk: [UInt8]) throws(IMAPError) {
        reader.append(chunk)
        while let response = try reader.nextResponse() {
            handle(response)
        }
    }

    private func handle(_ response: IMAPResponse) {
        switch response {
        case .continuation:
            handleContinuation()
        case let .tagged(tag, status, code, text):
            complete(tag: tag, result: IMAPCommandResult(status: status, code: code, text: text, untagged: []))
        case let .status(status, code, text):
            let result = IMAPCommandResult(status: status, code: code, text: text, untagged: [])
            if pending?.kind == .greeting {
                finishGreeting(result)
            } else if pending == nil, !greetingSeen {
                greetingSeen = true
                earlyGreeting = result
            } else {
                route(response)
            }
        default:
            route(response)
        }
    }

    private func finishGreeting(_ result: IMAPCommandResult) {
        greetingSeen = true
        guard let current = pending else { return }
        pending = nil
        current.result?.resume(returning: result)
    }

    private func route(_ response: IMAPResponse) {
        guard let current = pending else { return }
        if current.kind == .idle {
            if let event = IMAPEvent(response) { current.idleSink?.yield(event) }
        } else {
            pending?.untagged.append(response)
        }
    }

    private func handleContinuation() {
        guard var current = pending else { return }
        if current.kind == .idle, let ready = current.idleReady {
            current.idleReady = nil
            pending = current
            ready.resume()
        } else if !current.chunks.isEmpty {
            let chunk = current.chunks.removeFirst()
            pending = current
            write(chunk)
        }
    }

    private func complete(tag: String, result: IMAPCommandResult) {
        guard let current = pending, current.tag == tag else {
            logger.error("tagged response without a matching command")
            return
        }
        pending = nil
        switch current.kind {
        case .command:
            var full = result
            full.untagged = current.untagged
            current.result?.resume(returning: full)
        case .idle:
            if let ready = current.idleReady {
                ready.resume(throwing: IMAPError.commandFailed(code: result.code, text: result.text))
            } else {
                idleTimer?.cancel()
                doneTimer?.cancel()
                current.idleSink?.finish()
                release()
            }
        case .greeting:
            break
        }
    }

    private func failConnection(_ error: IMAPError) {
        guard closedError == nil else { return }
        closedError = error
        readTask?.cancel()
        idleTimer?.cancel()
        doneTimer?.cancel()
        Task { [transport] in await transport.close() }
        if let current = pending {
            pending = nil
            current.result?.resume(throwing: error)
            current.idleReady?.resume(throwing: error)
            current.idleSink?.finish()
        }
        let waiting = waiters
        waiters = []
        for waiter in waiting { waiter.resume() }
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
