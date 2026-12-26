import Foundation
import os

/// A message to submit: the envelope plus the raw RFC 5322 bytes (headers, blank line, body).
public struct SMTPMessage: Sendable, Equatable {
    /// The envelope sender (MAIL FROM), a bare address.
    public var sender: String
    /// Every envelope recipient (RCPT TO): To, Cc and Bcc together. Strip the `Bcc:` header from `data` before submitting.
    public var recipients: [String]
    public var data: Data

    public init(sender: String, recipients: [String], data: Data) {
        self.sender = sender
        self.recipients = recipients
        self.data = data
    }
}

/// Submits mail to an SMTP server over implicit TLS (Gmail: smtp.gmail.com:465). Every `verify` and `send` opens its own
/// connection, so calls never interleave. Credentials are never logged.
public actor SMTPClient {
    public struct Configuration: Sendable {
        public var host: String
        public var port: UInt16
        public var username: String
        public var password: String
        /// The name announced in EHLO.
        public var clientName: String
        public var timeout: Duration

        public init(
            host: String = "smtp.gmail.com", port: UInt16 = 465, username: String, password: String,
            clientName: String = "localhost", timeout: Duration = .seconds(30)
        ) {
            self.host = host
            self.port = port
            self.username = username
            self.password = password
            self.clientName = clientName
            self.timeout = timeout
        }
    }

    private let configuration: Configuration
    private let makeTransport: @Sendable () -> any SMTPTransport

    public init(configuration: Configuration) {
        self.init(configuration: configuration) { NWSMTPTransport(host: configuration.host, port: configuration.port) }
    }

    init(configuration: Configuration, makeTransport: @escaping @Sendable () -> any SMTPTransport) {
        self.configuration = configuration
        self.makeTransport = makeTransport
    }

    /// Connects and authenticates, nothing else: proves the credentials work without sending mail.
    public func verify() async throws(SMTPError) {
        let session = SMTPSession(transport: makeTransport(), timeout: configuration.timeout)
        do {
            _ = try await open(session)
            await session.quit()
        } catch {
            await session.close()
            throw error
        }
    }

    /// Submits `message`. Throws `rejectedRecipient` for the first refused recipient, so nothing is sent unless every
    /// recipient was accepted.
    public func send(_ message: SMTPMessage) async throws(SMTPError) {
        let recipients = Self.unique(message.recipients)
        guard !recipients.isEmpty else { throw .noRecipients }
        guard Self.isSafeAddress(message.sender) else { throw .rejectedSender("invalid sender address") }
        for address in recipients where !Self.isSafeAddress(address) {
            throw .rejectedRecipient(address: address, reply: "invalid address")
        }
        let session = SMTPSession(transport: makeTransport(), timeout: configuration.timeout)
        do throws(SMTPError) {
            let capabilities = try await open(session)
            if let limit = capabilities.size, message.data.count > limit { throw .messageTooLarge(limit: limit) }
            try await submit(message, recipients: recipients, capabilities: capabilities, over: session)
            await session.quit()
        } catch {
            await session.close()
            throw error
        }
    }

    // MARK: Dialogue

    struct Capabilities {
        var mechanisms: [String] = []
        var size: Int?
    }

    private func open(_ session: SMTPSession) async throws(SMTPError) -> Capabilities {
        try await session.connect()
        let greeting = try await session.readReply()
        guard greeting.code == 220 else { throw Self.failure(greeting) }
        let hello = try await session.command("EHLO " + configuration.clientName)
        guard hello.isPositive else { throw Self.failure(hello) }
        let capabilities = Self.parseCapabilities(hello)
        try await authenticate(session, capabilities: capabilities)
        return capabilities
    }

    private func authenticate(_ session: SMTPSession, capabilities: Capabilities) async throws(SMTPError) {
        let mechanisms = capabilities.mechanisms
        if mechanisms.contains("PLAIN") {
            let token = Data(([0] + Array(configuration.username.utf8) + [0] + Array(configuration.password.utf8))).base64EncodedString()
            let reply = try await session.command("AUTH PLAIN " + token)
            if reply.code == 235 { return }
            // 504 / 502: the mechanism is not usable here; fall through to LOGIN when it is offered.
            guard [502, 504].contains(reply.code), mechanisms.contains("LOGIN") else { throw Self.authFailure(reply) }
        } else if !mechanisms.contains("LOGIN") {
            throw .authenticationUnsupported
        }
        let start = try await session.command("AUTH LOGIN")
        guard start.code == 334 else { throw Self.authFailure(start) }
        let user = try await session.command(Data(configuration.username.utf8).base64EncodedString())
        guard user.code == 334 else { throw Self.authFailure(user) }
        let result = try await session.command(Data(configuration.password.utf8).base64EncodedString())
        guard result.code == 235 else { throw Self.authFailure(result) }
    }

    private func submit(
        _ message: SMTPMessage, recipients: [String], capabilities: Capabilities, over session: SMTPSession
    ) async throws(SMTPError) {
        let encoded = SMTPDataEncoder.encode(message.data)
        var from = "MAIL FROM:<\(message.sender)>"
        if capabilities.size != nil { from += " SIZE=\(message.data.count)" }
        let mail = try await session.command(from)
        guard mail.isPositive else { throw mail.code == 552 ? .messageTooLarge(limit: capabilities.size) : Self.senderFailure(mail) }
        for address in recipients {
            let reply = try await session.command("RCPT TO:<\(address)>")
            guard reply.isPositive else {
                if reply.code >= 500 { throw .rejectedRecipient(address: address, reply: reply.text) }
                throw Self.failure(reply)
            }
        }
        let data = try await session.command("DATA")
        guard data.code == 354 else { throw Self.failure(data) }
        try await session.write(encoded)
        let done = try await session.readReply()
        guard done.isPositive else { throw done.code == 552 ? .messageTooLarge(limit: capabilities.size) : Self.failure(done) }
    }

    // MARK: Helpers

    static func parseCapabilities(_ reply: SMTPReply) -> Capabilities {
        var capabilities = Capabilities()
        for line in reply.lines.dropFirst() {
            let words = line.uppercased().split(separator: " ").map(String.init)
            guard let keyword = words.first else { continue }
            if keyword == "AUTH" {
                capabilities.mechanisms.append(contentsOf: words.dropFirst())
            } else if keyword.hasPrefix("AUTH=") {
                capabilities.mechanisms.append(String(keyword.dropFirst(5)))
                capabilities.mechanisms.append(contentsOf: words.dropFirst())
            } else if keyword == "SIZE", words.count > 1, let size = Int(words[1]), size > 0 {
                capabilities.size = size
            }
        }
        return capabilities
    }

    static func failure(_ reply: SMTPReply) -> SMTPError {
        reply.code >= 500 ? .permanentFailure(code: reply.code, text: reply.text) : .transientFailure(code: reply.code, text: reply.text)
    }

    private static func authFailure(_ reply: SMTPReply) -> SMTPError {
        [530, 534, 535, 538].contains(reply.code) ? .authenticationFailed(reply.text) : failure(reply)
    }

    private static func senderFailure(_ reply: SMTPReply) -> SMTPError {
        reply.code >= 500 ? .rejectedSender(reply.text) : failure(reply)
    }

    private static func unique(_ addresses: [String]) -> [String] {
        var seen = Set<String>()
        return addresses.filter { seen.insert($0.lowercased()).inserted }
    }

    /// An envelope address must not carry anything that could break out of `<...>` into another command.
    static func isSafeAddress(_ address: String) -> Bool {
        guard !address.isEmpty, address.utf8.count <= 254, address.contains("@") else { return false }
        return !address.unicodeScalars.contains { $0.value <= 0x20 || $0 == "<" || $0 == ">" || $0.value == 0x7F }
    }
}

/// One connection's worth of dialogue. Replies are read with a timer: when it fires the transport is closed, which ends the
/// pending read.
actor SMTPSession {
    private let transport: any SMTPTransport
    private let timeout: Duration
    private var reader = SMTPReplyReader()
    private var timedOut = false

    init(transport: any SMTPTransport, timeout: Duration) {
        self.transport = transport
        self.timeout = timeout
    }

    func connect() async throws(SMTPError) {
        let timer = Task { [timeout] in
            try? await Task.sleep(for: timeout)
            guard !Task.isCancelled else { return }
            self.expire()
        }
        defer { timer.cancel() }
        do {
            try await transport.start()
        } catch {
            throw timedOut ? .timeout : error
        }
    }

    func command(_ text: String) async throws(SMTPError) -> SMTPReply {
        try await write(Array((text + "\r\n").utf8))
        return try await readReply()
    }

    func write(_ bytes: [UInt8]) async throws(SMTPError) {
        do {
            try await transport.send(bytes)
        } catch {
            throw timedOut ? .timeout : error
        }
    }

    func readReply() async throws(SMTPError) -> SMTPReply {
        while true {
            if let reply = try reader.nextReply() { return reply }
            let timer = Task { [timeout] in
                try? await Task.sleep(for: timeout)
                guard !Task.isCancelled else { return }
                self.expire()
            }
            defer { timer.cancel() }
            let chunk: [UInt8]
            do {
                chunk = try await transport.receive()
            } catch {
                throw timedOut ? .timeout : error
            }
            if timedOut { throw .timeout }
            if chunk.isEmpty { throw .connection("the server closed the connection") }
            reader.append(chunk)
        }
    }

    /// QUIT, best effort, then close.
    func quit() async {
        _ = try? await command("QUIT")
        await transport.close()
    }

    func close() async {
        await transport.close()
    }

    private func expire() {
        timedOut = true
        Task { [transport] in await transport.close() }
    }
}
