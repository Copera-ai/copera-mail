import Foundation
import os

/// What a finished command produced: the tagged status plus every untagged response received meanwhile.
public struct IMAPCommandResult: Sendable, Equatable {
    public var status: IMAPStatus
    public var code: IMAPResponseCode?
    public var text: String
    public var untagged: [IMAPResponse]
}

/// One IMAP connection. Several tagged commands can be in flight at once (pipelining): they are written in submission order,
/// answered by tag, and the untagged responses that arrive before a command's tagged completion belong to the oldest command
/// still in flight (servers execute pipelined commands in order). IDLE, COMPRESS and `connect` are exclusive: they wait for the
/// pipeline to drain. Responses are read by a background task and routed here. Never logs command text, so credentials cannot leak.
public actor IMAPConnection {
    /// How a finished command reports back.
    enum Delivery {
        case continuation(CheckedContinuation<IMAPCommandResult, any Error>)
        case batch(Int)
    }

    struct Pending {
        let tag: String
        /// Literal continuations still to send (every synchronizing literal ends a chunk).
        var chunks: [[UInt8]]
        var untagged: [IMAPResponse] = []
        var delivery: Delivery?
        var exclusive = false
        var compress = false
        var timeout: Task<Void, Never>?
        var isIdle = false
        var idleReady: CheckedContinuation<Void, any Error>?
        var idleSink: AsyncStream<IMAPEvent>.Continuation?
        var doneSent = false
    }

    /// A stream of pipelined FETCH commands that is topped up as completions arrive.
    struct Batch {
        var prefix: String
        var items: String
        var sets: [String]
        var changedSince: UInt64?
        var window: Int
        var nextIndex = 0
        var outstanding = 0
        var failed = false
        var sink: AsyncThrowingStream<IMAPFetchData, any Error>.Continuation
    }

    let commandTimeout: Duration
    let logger = Logger(subsystem: "dev.christiancuri.gnative", category: "imap")

    private let transport: any IMAPTransport
    private let outbound: AsyncStream<[UInt8]>
    private let outboundSink: AsyncStream<[UInt8]>.Continuation

    private var reader = IMAPResponseReader()
    private var readTask: Task<Void, Never>?
    private var writeTask: Task<Void, Never>?
    var idleTimer: Task<Void, Never>?
    var doneTimer: Task<Void, Never>?
    private var started = false
    private var earlyGreeting: IMAPCommandResult?
    private var greetingWaiter: CheckedContinuation<IMAPCommandResult, any Error>?
    private var greetingSeen = false
    var closedError: IMAPError?
    private var tagCounter = 0

    var inflight: [String: Pending] = [:]
    /// Tags in submission order; the head receives the untagged responses.
    private var order: [String] = []
    /// The tag of a command whose literal is being sent: nothing else may be written until it is complete.
    private var literalOwner: String?
    private var backlog: [(tag: String, chunks: [[UInt8]])] = []
    var exclusiveHeld = false
    private var exclusiveWaiting = 0
    private var gateWaiters: [CheckedContinuation<Void, Never>] = []
    var idleTag: String?
    var idleStopRequested = false

    var batches: [Int: Batch] = [:]
    var batchCounter = 0

    private var inflater: RawInflater?
    private var deflating = false
    private var compressionSwitchPending = false

    /// Server capabilities seen so far (greeting, LOGIN response code or CAPABILITY command).
    public internal(set) var capabilities: [String] = []

    /// True once the connection failed or was closed; every later command throws.
    public var isClosed: Bool { closedError != nil }

    /// True after COMPRESS DEFLATE was accepted.
    public var isCompressed: Bool { deflating }

    public init(host: String = "imap.gmail.com", port: UInt16 = 993, commandTimeout: Duration = .seconds(30)) {
        self.init(transport: NWTransport(host: host, port: port), commandTimeout: commandTimeout)
    }

    init(transport: any IMAPTransport, commandTimeout: Duration = .seconds(30)) {
        self.transport = transport
        self.commandTimeout = commandTimeout
        (outbound, outboundSink) = AsyncStream<[UInt8]>.makeStream(bufferingPolicy: .unbounded)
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
        startWriting()
        startReading()
        let greeting: IMAPCommandResult
        if let early = earlyGreeting {
            greeting = early
        } else {
            do {
                greeting = try await withCheckedThrowingContinuation { (waiter: CheckedContinuation<IMAPCommandResult, any Error>) in
                    if let closedError {
                        waiter.resume(throwing: closedError)
                    } else {
                        greetingWaiter = waiter
                    }
                }
            } catch {
                throw Self.map(error)
            }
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

    public func hasCapability(_ name: String) -> Bool {
        capabilities.contains { $0.caseInsensitiveCompare(name) == .orderedSame }
    }

    // MARK: Execution

    func executeChecked(_ command: IMAPCommandBuilder) async throws(IMAPError) -> IMAPCommandResult {
        let result = try await execute(command)
        guard result.status == .ok else { throw .commandFailed(code: result.code, text: result.text) }
        return result
    }

    func execute(_ command: IMAPCommandBuilder, exclusive: Bool = false, compress: Bool = false) async throws(IMAPError) -> IMAPCommandResult {
        try await admit(exclusive: exclusive)
        do {
            return try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<IMAPCommandResult, any Error>) in
                submit(command, delivery: .continuation(continuation), exclusive: exclusive, compress: compress)
            }
        } catch {
            throw Self.map(error)
        }
    }

    /// Waits until the pipeline may take a command: normal commands wait for a running or waiting exclusive one, an exclusive
    /// command waits for the pipeline to drain.
    func admit(exclusive: Bool) async throws(IMAPError) {
        if exclusive { exclusiveWaiting += 1 }
        defer { if exclusive { exclusiveWaiting -= 1 } }
        while true {
            if let closedError { throw closedError }
            let blocked = exclusive ? (exclusiveHeld || !inflight.isEmpty) : (exclusiveHeld || exclusiveWaiting > 0)
            if !blocked { break }
            await withCheckedContinuation { gateWaiters.append($0) }
        }
        if exclusive { exclusiveHeld = true }
    }

    private func wakeGate() {
        let waiting = gateWaiters
        gateWaiters = []
        for waiter in waiting { waiter.resume() }
    }

    func submit(_ command: IMAPCommandBuilder, delivery: Delivery, exclusive: Bool = false, compress: Bool = false) {
        if let closedError {
            fail(delivery, with: closedError)
            if exclusive { exclusiveHeld = false }
            return
        }
        let tag = nextTag()
        var pending = Pending(tag: tag, chunks: [], delivery: delivery)
        let chunks = command.chunks(tag: tag)
        pending.chunks = Array(chunks.dropFirst())
        pending.exclusive = exclusive
        pending.compress = compress
        pending.timeout = timeoutTask(tag: tag)
        register(pending)
        dispatch(tag: tag, chunks: chunks)
    }

    func register(_ pending: Pending) {
        inflight[pending.tag] = pending
        order.append(pending.tag)
    }

    func timeoutTask(tag: String) -> Task<Void, Never> {
        Task { [commandTimeout] in
            try? await Task.sleep(for: commandTimeout)
            guard !Task.isCancelled else { return }
            self.timedOut(tag: tag)
        }
    }

    private func fail(_ delivery: Delivery?, with error: IMAPError) {
        if case let .continuation(continuation)? = delivery { continuation.resume(throwing: error) }
    }

    func nextTag() -> String {
        tagCounter += 1
        return "G" + String(tagCounter)
    }

    // MARK: Writing

    func dispatch(tag: String, chunks: [[UInt8]]) {
        if literalOwner != nil {
            backlog.append((tag, chunks))
        } else {
            startSending(tag: tag, chunks: chunks)
        }
    }

    private func startSending(tag: String, chunks: [[UInt8]]) {
        write(chunks[0])
        if chunks.count > 1 { literalOwner = tag }
    }

    private func drainBacklog() {
        while literalOwner == nil, !backlog.isEmpty {
            let next = backlog.removeFirst()
            guard inflight[next.tag] != nil else { continue }
            startSending(tag: next.tag, chunks: next.chunks)
        }
    }

    func write(_ bytes: [UInt8]) {
        outboundSink.yield(deflating ? IMAPDeflate.storedBlocks(bytes) : bytes)
    }

    private func startWriting() {
        writeTask = Task { [transport, outbound] in
            for await bytes in outbound {
                do {
                    try await transport.send(bytes)
                } catch {
                    self.failConnection(Self.map(error))
                    return
                }
            }
        }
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
        if let inflater {
            reader.append(try inflater.inflate(chunk))
        } else {
            reader.append(chunk)
        }
        while let response = try reader.nextResponse() {
            handle(response)
            if compressionSwitchPending {
                // The bytes after the tagged OK of COMPRESS are already deflated.
                compressionSwitchPending = false
                let rest = reader.takeRemainder()
                if !rest.isEmpty { try ingest(rest) }
                return
            }
        }
    }

    private func handle(_ response: IMAPResponse) {
        switch response {
        case .continuation:
            handleContinuation()
        case let .tagged(tag, status, code, text):
            complete(tag: tag, result: IMAPCommandResult(status: status, code: code, text: text, untagged: []))
        case let .status(status, code, text):
            if !greetingSeen {
                greetingSeen = true
                let result = IMAPCommandResult(status: status, code: code, text: text, untagged: [])
                if let waiter = greetingWaiter {
                    greetingWaiter = nil
                    waiter.resume(returning: result)
                } else {
                    earlyGreeting = result
                }
            } else {
                route(response)
            }
        default:
            route(response)
        }
    }

    private func route(_ response: IMAPResponse) {
        guard let head = order.first, let current = inflight[head] else { return }
        if current.isIdle {
            if let event = IMAPEvent(response) { current.idleSink?.yield(event) }
            return
        }
        if case let .batch(id)? = current.delivery {
            if case let .fetch(data) = response { batches[id]?.sink.yield(data) }
            return
        }
        inflight[head]?.untagged.append(response)
    }

    private func handleContinuation() {
        if let id = idleTag, var idle = inflight[id], let ready = idle.idleReady {
            idle.idleReady = nil
            inflight[id] = idle
            ready.resume()
            return
        }
        guard let owner = literalOwner, var current = inflight[owner], !current.chunks.isEmpty else { return }
        let chunk = current.chunks.removeFirst()
        inflight[owner] = current
        write(chunk)
        if current.chunks.isEmpty {
            literalOwner = nil
            drainBacklog()
        }
    }

    private func complete(tag: String, result: IMAPCommandResult) {
        guard let current = inflight.removeValue(forKey: tag) else {
            logger.error("tagged response without a matching command")
            return
        }
        order.removeAll { $0 == tag }
        current.timeout?.cancel()
        if literalOwner == tag {
            literalOwner = nil
            drainBacklog()
        }
        if current.exclusive { exclusiveHeld = false }
        defer { wakeGate() }
        if current.isIdle {
            idleTag = nil
            if let ready = current.idleReady {
                ready.resume(throwing: IMAPError.commandFailed(code: result.code, text: result.text))
            } else {
                idleTimer?.cancel()
                doneTimer?.cancel()
                current.idleSink?.finish()
            }
            return
        }
        if current.compress, result.status == .ok { switchToCompression() }
        switch current.delivery {
        case let .continuation(continuation)?:
            var full = result
            full.untagged = current.untagged
            continuation.resume(returning: full)
        case let .batch(id)?:
            batchCompleted(id, result: result)
        case nil:
            break
        }
    }

    private func switchToCompression() {
        do {
            inflater = try RawInflater()
            deflating = true
            compressionSwitchPending = true
        } catch {
            failConnection(error)
        }
    }

    // MARK: Failure

    func timedOut(tag: String) {
        guard inflight[tag] != nil else { return }
        logger.error("imap command timed out")
        failConnection(.timeout)
    }

    static func map(_ error: any Error) -> IMAPError {
        (error as? IMAPError) ?? .connection("\(error)")
    }

    func failConnection(_ error: IMAPError) {
        guard closedError == nil else { return }
        closedError = error
        readTask?.cancel()
        writeTask?.cancel()
        outboundSink.finish()
        idleTimer?.cancel()
        doneTimer?.cancel()
        Task { [transport] in await transport.close() }
        if let waiter = greetingWaiter {
            greetingWaiter = nil
            waiter.resume(throwing: error)
        }
        let current = inflight
        inflight = [:]
        order = []
        backlog = []
        literalOwner = nil
        exclusiveHeld = false
        for pending in current.values {
            pending.timeout?.cancel()
            fail(pending.delivery, with: error)
            pending.idleReady?.resume(throwing: error)
            pending.idleSink?.finish()
        }
        let open = batches
        batches = [:]
        for batch in open.values { batch.sink.finish(throwing: error) }
        wakeGate()
    }
}
