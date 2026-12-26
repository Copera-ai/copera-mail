import Foundation
@testable import GNImap
import Testing

/// A scripted server: every time the client sends bytes, `script` decides what the server answers.
private actor FakeTransport: IMAPTransport {
    private var inbound: [[UInt8]] = []
    private var waiter: CheckedContinuation<[UInt8], Never>?
    private(set) var sent: [String] = []
    private var closed = false
    private let greeting: String?
    private let script: @Sendable (String) -> [String]

    init(greeting: String? = "* OK [CAPABILITY IMAP4rev1 IDLE] ready\r\n", script: @escaping @Sendable (String) -> [String]) {
        self.greeting = greeting
        self.script = script
    }

    func start() async throws(IMAPError) {
        if let greeting { push(greeting) }
    }

    func send(_ bytes: [UInt8]) async throws(IMAPError) {
        let text = utf8String(bytes)
        sent.append(text)
        for line in script(text) { push(line) }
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
        let bytes = Array(text.utf8)
        if let waiter {
            self.waiter = nil
            waiter.resume(returning: bytes)
        } else {
            inbound.append(bytes)
        }
    }
}

private func tag(of text: String) -> String {
    String(text.split(separator: " ").first ?? "")
}

@Suite("IMAP connection")
struct IMAPConnectionTests {
    @Test func loginSelectAndFetch() async throws {
        let transport = FakeTransport { text in
            let tag = tag(of: text)
            if text.contains(" LOGIN ") { return ["\(tag) OK [CAPABILITY IMAP4rev1 X-GM-EXT-1] logged in\r\n"] }
            if text.contains(" EXAMINE ") {
                return [
                    "* 3 EXISTS\r\n", "* OK [UIDVALIDITY 55] v\r\n", "* OK [UIDNEXT 9] n\r\n",
                    "* OK [HIGHESTMODSEQ 77] m\r\n", "\(tag) OK [READ-ONLY] done\r\n",
                ]
            }
            if text.contains(" UID FETCH ") {
                return ["* 1 FETCH (UID 4 FLAGS (\\Seen))\r\n* 2 FETCH (UID 5 FLAGS ())\r\n", "\(tag) OK done\r\n"]
            }
            return ["\(tag) BAD unknown\r\n"]
        }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        try await connection.login(user: "tester@example.test", password: "secret")
        #expect(await connection.capabilities.contains("X-GM-EXT-1"))
        let status = try await connection.select("INBOX", readOnly: true)
        #expect(status.exists == 3 && status.uidValidity == 55 && status.uidNext == 9 && status.highestModSeq == 77 && status.readOnly)
        let fetched = try await connection.uidFetch(set: "1:*", items: "UID FLAGS", changedSince: 10)
        #expect(fetched.map(\.uid) == [4, 5])
        #expect(await transport.sent.last?.contains("(CHANGEDSINCE 10)") == true)
        await connection.close()
    }

    @Test func wrongPasswordSurfacesAuthenticationFailed() async throws {
        let transport = FakeTransport { text in
            ["\(tag(of: text)) NO [AUTHENTICATIONFAILED] Invalid credentials (Failure)\r\n"]
        }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        await #expect(throws: IMAPError.authenticationFailed("Invalid credentials (Failure)")) {
            try await connection.login(user: "tester@example.test", password: "wrong")
        }
        await connection.close()
    }

    @Test func nonASCIISearchGoesOutAsALiteralAfterTheContinuation() async throws {
        let transport = FakeTransport { text in
            if text.hasSuffix("{5}\r\n") { return ["+ go ahead\r\n"] }
            if text.hasPrefix("caf") { return ["* SEARCH 10 11\r\n", "G1 OK done\r\n"] }
            return ["G1 BAD\r\n"]
        }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        let uids = try await connection.uidSearch(gmRaw: "caf\u{E9}")
        #expect(uids == [10, 11])
        #expect(await transport.sent.count == 2)
        await connection.close()
    }

    @Test func commandFailedCarriesCodeAndText() async throws {
        let transport = FakeTransport { text in ["\(tag(of: text)) NO [NONEXISTENT] Unknown Mailbox\r\n"] }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        await #expect(throws: IMAPError.commandFailed(code: .other(name: "NONEXISTENT", argument: nil), text: "Unknown Mailbox")) {
            _ = try await connection.select("Nope")
        }
        await connection.close()
    }

    @Test func silentServerTimesOut() async throws {
        let transport = FakeTransport { _ in [] }
        let connection = IMAPConnection(transport: transport, commandTimeout: .milliseconds(150))
        try await connection.connect()
        await #expect(throws: IMAPError.timeout) { try await connection.capability() }
        await #expect(throws: IMAPError.self) { try await connection.capability() }
    }

    @Test func missingGreetingTimesOut() async throws {
        let transport = FakeTransport(greeting: nil) { _ in [] }
        let connection = IMAPConnection(transport: transport, commandTimeout: .milliseconds(150))
        await #expect(throws: IMAPError.timeout) { try await connection.connect() }
    }

    @Test func idleDeliversEventsAndDoneEndsIt() async throws {
        let transport = FakeTransport { text in
            let tag = tag(of: text)
            if text.hasSuffix(" IDLE\r\n") { return ["+ idling\r\n", "* 8 EXISTS\r\n", "* 2 EXPUNGE\r\n"] }
            if text == "DONE\r\n" { return ["G1 OK IDLE terminated\r\n"] }
            return ["\(tag) OK\r\n"]
        }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        let stream = try await connection.idle()
        var events: [IMAPEvent] = []
        for await event in stream {
            events.append(event)
            if events.count == 2 { await connection.stopIdle() }
        }
        #expect(events == [.exists(8), .expunge(2)])
        #expect(await transport.sent.contains("DONE\r\n"))
        await connection.close()
    }

    @Test func serverDropFailsThePendingCommand() async throws {
        let transport = FakeTransport { _ in [] }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        let result = Task { try await connection.capability() }
        try await Task.sleep(for: .milliseconds(50))
        await transport.close()
        await #expect(throws: IMAPError.self) { try await result.value }
    }
}
