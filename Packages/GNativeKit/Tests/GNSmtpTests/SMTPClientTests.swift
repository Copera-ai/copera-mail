import Foundation
@testable import GNSmtp
import os
import Testing

private func string(from bytes: [UInt8]) -> String {
    String(bytes: bytes, encoding: .utf8) ?? ""
}

/// A scripted SMTP server: `script` sees every chunk the client sends and returns what the server answers.
private actor FakeSMTPTransport: SMTPTransport {
    private var inbound: [[UInt8]] = []
    private var waiter: CheckedContinuation<[UInt8], Never>?
    private(set) var sent: [[UInt8]] = []
    private var closed = false
    private let greeting: String?
    private let script: @Sendable (String) -> [String]

    init(greeting: String? = "220 smtp.example.test ESMTP ready\r\n", script: @escaping @Sendable (String) -> [String]) {
        self.greeting = greeting
        self.script = script
    }

    var sentText: [String] { sent.map { string(from: $0) } }

    func start() async throws(SMTPError) {
        if let greeting { push(Array(greeting.utf8)) }
    }

    func send(_ bytes: [UInt8]) async throws(SMTPError) {
        sent.append(bytes)
        for reply in script(string(from: bytes)) { push(Array(reply.utf8)) }
    }

    func receive() async throws(SMTPError) -> [UInt8] {
        if !inbound.isEmpty { return inbound.removeFirst() }
        if closed { return [] }
        return await withCheckedContinuation { waiter = $0 }
    }

    func close() async {
        closed = true
        waiter?.resume(returning: [])
        waiter = nil
    }

    private func push(_ bytes: [UInt8]) {
        if let waiter {
            self.waiter = nil
            waiter.resume(returning: bytes)
        } else {
            inbound.append(bytes)
        }
    }
}

private let ehloGmailLike = "250-smtp.example.test at your service\r\n250-SIZE 35882577\r\n250-8BITMIME\r\n250-AUTH LOGIN PLAIN XOAUTH2\r\n250 SMTPUTF8\r\n"

private func client(
    timeout: Duration = .seconds(5), transport: FakeSMTPTransport
) -> SMTPClient {
    SMTPClient(
        configuration: .init(host: "smtp.example.test", username: "tester@example.test", password: "secret", timeout: timeout),
        makeTransport: { transport }
    )
}

private func plainToken(user: String = "tester@example.test", password: String = "secret") -> String {
    Data(([0] + Array(user.utf8) + [0] + Array(password.utf8))).base64EncodedString()
}

/// The server a normal submission talks to.
private func acceptingServer(
    ehlo: String = ehloGmailLike, onRecipient: @escaping @Sendable (String) -> String = { _ in "250 2.1.5 OK\r\n" },
    body: Box<[UInt8]> = Box([]), inData: Box<Bool> = Box(false)
) -> @Sendable (String) -> [String] {
    { text in
        if inData.value {
            body.update { $0.append(contentsOf: Array(text.utf8)) }
            return text.hasSuffix("\r\n.\r\n") ? { inData.value = false; return ["250 2.0.0 OK queued\r\n"] }() : []
        }
        if text.hasPrefix("EHLO ") { return [ehlo] }
        if text.hasPrefix("AUTH PLAIN ") { return ["235 2.7.0 Accepted\r\n"] }
        if text.hasPrefix("MAIL FROM:") { return ["250 2.1.0 OK\r\n"] }
        if text.hasPrefix("RCPT TO:") { return [onRecipient(text)] }
        if text == "DATA\r\n" {
            inData.value = true
            return ["354 Go ahead\r\n"]
        }
        if text == "QUIT\r\n" { return ["221 2.0.0 closing\r\n"] }
        return ["500 5.5.1 unknown\r\n"]
    }
}

private func message(_ text: String = "Subject: Hi\r\n\r\nBody\r\n", recipients: [String] = ["to@example.test"]) -> SMTPMessage {
    SMTPMessage(sender: "tester@example.test", recipients: recipients, data: Data(text.utf8))
}

/// Box is shared with the other test target only by copy; this one is local to SMTP tests.
private final class Box<Value: Sendable>: Sendable {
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

@Suite("SMTP client")
struct SMTPClientTests {
    @Test func verifyOnlyAuthenticates() async throws {
        let transport = FakeSMTPTransport(script: acceptingServer())
        try await client(transport: transport).verify()
        let sent = await transport.sentText
        #expect(sent == ["EHLO localhost\r\n", "AUTH PLAIN \(plainToken())\r\n", "QUIT\r\n"])
    }

    @Test func multiLineEhloReplyIsParsed() throws {
        var reader = SMTPReplyReader()
        reader.append(Array(ehloGmailLike.utf8))
        let reply = try #require(try reader.nextReply())
        #expect(reply.code == 250 && reply.lines.count == 5 && reply.lines[0] == "smtp.example.test at your service")
        let capabilities = SMTPClient.parseCapabilities(reply)
        #expect(capabilities.mechanisms == ["LOGIN", "PLAIN", "XOAUTH2"] && capabilities.size == 35_882_577)
    }

    @Test func repliesAreReassembledFromOddChunks() throws {
        var reader = SMTPReplyReader()
        var replies: [SMTPReply] = []
        for piece in ["25", "0-first\r", "\n250 sec", "ond\r\n354 go\n"] {
            reader.append(Array(piece.utf8))
            while let reply = try reader.nextReply() { replies.append(reply) }
        }
        #expect(replies == [SMTPReply(code: 250, lines: ["first", "second"]), SMTPReply(code: 354, lines: ["go"])])
    }

    @Test func malformedRepliesAreProtocolViolations() {
        var reader = SMTPReplyReader()
        reader.append(Array("hello there\r\n".utf8))
        #expect(throws: SMTPError.protocolViolation("malformed reply line")) { try reader.nextReply() }
    }

    @Test func authenticationFailureIsTyped() async throws {
        let transport = FakeSMTPTransport { text in
            if text.hasPrefix("EHLO ") { return [ehloGmailLike] }
            if text.hasPrefix("AUTH PLAIN ") { return ["535-5.7.8 Username and Password not accepted.\r\n535 5.7.8 Learn more\r\n"] }
            return ["221 bye\r\n"]
        }
        await #expect(throws: SMTPError.authenticationFailed("5.7.8 Username and Password not accepted. 5.7.8 Learn more")) {
            try await client(transport: transport).verify()
        }
    }

    @Test func fallsBackToLoginWhenPlainIsNotOffered() async throws {
        let transport = FakeSMTPTransport { text in
            if text.hasPrefix("EHLO ") { return ["250-host\r\n250 AUTH LOGIN\r\n"] }
            if text == "AUTH LOGIN\r\n" { return ["334 VXNlcm5hbWU6\r\n"] }
            if text == Data("tester@example.test".utf8).base64EncodedString() + "\r\n" { return ["334 UGFzc3dvcmQ6\r\n"] }
            if text == Data("secret".utf8).base64EncodedString() + "\r\n" { return ["235 ok\r\n"] }
            return ["221 bye\r\n"]
        }
        try await client(transport: transport).verify()
        #expect(await transport.sentText.count == 5)
    }

    @Test func plainRefusedAsUnsupportedFallsBackToLogin() async throws {
        let transport = FakeSMTPTransport { text in
            if text.hasPrefix("EHLO ") { return ["250-host\r\n250 AUTH PLAIN LOGIN\r\n"] }
            if text.hasPrefix("AUTH PLAIN") { return ["504 mechanism not supported\r\n"] }
            if text == "AUTH LOGIN\r\n" { return ["334 VXNlcm5hbWU6\r\n"] }
            if text.hasPrefix("dGVzdGVy") { return ["334 UGFzc3dvcmQ6\r\n"] }
            if text.hasPrefix("c2VjcmV0") { return ["235 ok\r\n"] }
            return ["221 bye\r\n"]
        }
        try await client(transport: transport).verify()
    }

    @Test func noUsableMechanismIsReported() async throws {
        let transport = FakeSMTPTransport { _ in ["250-host\r\n250 AUTH XOAUTH2\r\n"] }
        await #expect(throws: SMTPError.authenticationUnsupported) { try await client(transport: transport).verify() }
    }

    @Test func sendsEnvelopeToEveryRecipientAndDotStuffsTheBody() async throws {
        let body = Box<[UInt8]>([])
        let transport = FakeSMTPTransport(script: acceptingServer(body: body))
        let text = "Subject: Dots\r\n\r\n.hidden line\r\n..two\r\nplain\r\n"
        try await client(transport: transport).send(message(text, recipients: ["a@example.test", "b@example.test", "A@example.test"]))
        let sent = await transport.sentText
        #expect(sent[0] == "EHLO localhost\r\n")
        #expect(sent[2] == "MAIL FROM:<tester@example.test> SIZE=\(text.utf8.count)\r\n")
        #expect(sent[3] == "RCPT TO:<a@example.test>\r\n" && sent[4] == "RCPT TO:<b@example.test>\r\n" && sent[5] == "DATA\r\n")
        #expect(string(from: body.value) == "Subject: Dots\r\n\r\n..hidden line\r\n...two\r\nplain\r\n.\r\n")
        #expect(sent.last == "QUIT\r\n")
    }

    @Test func dataEncoderNormalizesLineEndingsAndTerminates() {
        func encode(_ text: String) -> String { string(from: SMTPDataEncoder.encode(Data(text.utf8))) }
        #expect(encode("a\nb") == "a\r\nb\r\n.\r\n")
        #expect(encode(".\r\n") == "..\r\n.\r\n")
        #expect(encode("") == "\r\n.\r\n")
        #expect(encode("x\r\n.") == "x\r\n..\r\n.\r\n")
    }

    @Test func refusedRecipientAbortsBeforeData() async throws {
        let transport = FakeSMTPTransport(script: acceptingServer(onRecipient: { text in
            text.contains("bad@") ? "550 5.1.1 No such user\r\n" : "250 OK\r\n"
        }))
        await #expect(throws: SMTPError.rejectedRecipient(address: "bad@example.test", reply: "5.1.1 No such user")) {
            try await client(transport: transport).send(message(recipients: ["ok@example.test", "bad@example.test"]))
        }
        #expect(!(await transport.sentText.contains("DATA\r\n")))
    }

    @Test func temporaryRecipientFailureIsTransient() async throws {
        let transport = FakeSMTPTransport(script: acceptingServer(onRecipient: { _ in "452 4.2.2 mailbox full\r\n" }))
        await #expect(throws: SMTPError.transientFailure(code: 452, text: "4.2.2 mailbox full")) {
            try await client(transport: transport).send(message())
        }
    }

    @Test func messageOverTheAdvertisedSizeIsRefusedLocally() async throws {
        let transport = FakeSMTPTransport(script: acceptingServer(ehlo: "250-host\r\n250-SIZE 10\r\n250 AUTH PLAIN\r\n"))
        await #expect(throws: SMTPError.messageTooLarge(limit: 10)) {
            try await client(transport: transport).send(message(String(repeating: "x", count: 100)))
        }
        #expect(!(await transport.sentText.contains { $0.hasPrefix("MAIL FROM") }))
    }

    @Test func serverSideSizeRefusalAfterDataIsTyped() async throws {
        let inData = Box(false)
        let transport = FakeSMTPTransport { text in
            if inData.value { return text.hasSuffix("\r\n.\r\n") ? ["552 5.3.4 Message size exceeds limit\r\n"] : [] }
            if text.hasPrefix("EHLO ") { return ["250-host\r\n250 AUTH PLAIN\r\n"] }
            if text.hasPrefix("AUTH") { return ["235 ok\r\n"] }
            if text == "DATA\r\n" { inData.value = true; return ["354 go\r\n"] }
            if text == "QUIT\r\n" { return ["221 bye\r\n"] }
            return ["250 OK\r\n"]
        }
        await #expect(throws: SMTPError.messageTooLarge(limit: nil)) { try await client(transport: transport).send(message()) }
    }

    @Test func unsafeAddressesNeverReachTheWire() async throws {
        let transport = FakeSMTPTransport(script: acceptingServer())
        let sender = client(transport: transport)
        await #expect(throws: SMTPError.rejectedRecipient(address: "a@example.test>\r\nRSET", reply: "invalid address")) {
            try await sender.send(message(recipients: ["a@example.test>\r\nRSET"]))
        }
        await #expect(throws: SMTPError.noRecipients) { try await sender.send(message(recipients: [])) }
        #expect(await transport.sent.isEmpty)
    }

    @Test func silentServerTimesOut() async throws {
        let transport = FakeSMTPTransport(greeting: nil) { _ in [] }
        await #expect(throws: SMTPError.timeout) { try await client(timeout: .milliseconds(150), transport: transport).verify() }
    }

    @Test func unexpectedGreetingIsAFailure() async throws {
        let transport = FakeSMTPTransport(greeting: "554 5.3.2 not accepting mail\r\n") { _ in [] }
        await #expect(throws: SMTPError.permanentFailure(code: 554, text: "5.3.2 not accepting mail")) {
            try await client(transport: transport).verify()
        }
    }
}
