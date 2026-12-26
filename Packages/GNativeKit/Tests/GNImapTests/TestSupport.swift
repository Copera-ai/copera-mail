import Foundation
@testable import GNImap
import os

/// A scripted server working on bytes: every time the client sends a chunk, `script` decides what the server answers.
actor ScriptedTransport: IMAPTransport {
    private var inbound: [[UInt8]] = []
    private var waiter: CheckedContinuation<[UInt8], Never>?
    private(set) var sent: [[UInt8]] = []
    private var closed = false
    private let greeting: [UInt8]?
    private let startError: IMAPError?
    private let script: @Sendable ([UInt8]) -> [[UInt8]]

    init(
        greeting: String? = "* OK [CAPABILITY IMAP4rev1 IDLE] ready\r\n",
        startError: IMAPError? = nil,
        script: @escaping @Sendable ([UInt8]) -> [[UInt8]]
    ) {
        self.greeting = greeting.map { Array($0.utf8) }
        self.startError = startError
        self.script = script
    }

    var sentText: [String] { sent.map { utf8String($0) } }

    func start() async throws(IMAPError) {
        if let startError { throw startError }
        if let greeting { push(greeting) }
    }

    func send(_ bytes: [UInt8]) async throws(IMAPError) {
        sent.append(bytes)
        for chunk in script(bytes) { push(chunk) }
    }

    func receive() async throws(IMAPError) -> [UInt8] {
        if !inbound.isEmpty { return inbound.removeFirst() }
        if closed { return [] }
        return await withCheckedContinuation { waiter = $0 }
    }

    func close() async {
        closed = true
        waiter?.resume(returning: [])
        waiter = nil
    }

    func push(_ text: String) {
        push(Array(text.utf8))
    }

    func push(_ bytes: [UInt8]) {
        if let waiter {
            self.waiter = nil
            waiter.resume(returning: bytes)
        } else {
            inbound.append(bytes)
        }
    }
}

/// Server replies as byte chunks.
func chunks(_ texts: String...) -> [[UInt8]] {
    texts.map { Array($0.utf8) }
}

func commandTag(_ bytes: [UInt8]) -> String {
    String(utf8String(bytes).split(separator: " ").first ?? "")
}

/// A small thread-safe box for state shared between a script closure and a test.
final class Box<Value: Sendable>: Sendable {
    private let state: OSAllocatedUnfairLock<Value>

    init(_ value: Value) {
        state = OSAllocatedUnfairLock(initialState: value)
    }

    var value: Value {
        get { state.withLock { $0 } }
        set { state.withLock { $0 = newValue } }
    }

    func update<Output: Sendable>(_ body: @Sendable (inout Value) -> Output) -> Output {
        state.withLock { body(&$0) }
    }
}

/// A connected connection whose server answers with `script(tag, text)` for every chunk the client sends.
func connected(
    greeting: String = "* OK [CAPABILITY IMAP4rev1 CONDSTORE MOVE UIDPLUS] ready\r\n",
    commandTimeout: Duration = .seconds(30),
    script: @escaping @Sendable (_ tag: String, _ text: String) -> [String]
) async throws -> (IMAPConnection, ScriptedTransport) {
    let transport = ScriptedTransport(greeting: greeting) { bytes in
        script(commandTag(bytes), utf8String(bytes)).map { Array($0.utf8) }
    }
    let connection = IMAPConnection(transport: transport, commandTimeout: commandTimeout)
    try await connection.connect()
    return (connection, transport)
}
