import Foundation
import os

/// The two connections an account keeps: one for commands, one for IDLE. Each is opened on demand, authenticated (compression
/// and CONDSTORE negotiated), and reopened with exponential backoff after it drops. A refused password is terminal: every later
/// call throws `authenticationFailed` until `updatePassword` is called, so a revoked App Password never turns into a retry loop.
public actor IMAPConnectionPool {
    /// The two roles; a role never borrows the other's connection because IDLE blocks its connection.
    public enum Role: Sendable, Hashable {
        case command
        case idle
    }

    private let user: String
    private var password: String
    private let makeConnection: @Sendable () -> IMAPConnection
    private let pause: @Sendable (Duration) async -> Void
    private let maxAttempts: Int
    private let baseDelay: Duration
    private let maxDelay: Duration
    private let logger = Logger(subsystem: "dev.christiancuri.gnative", category: "imap")

    private var connections: [Role: IMAPConnection] = [:]
    private var opening: [Role: Task<IMAPConnection, any Error>] = [:]
    private var terminal: IMAPError?
    private var failures = 0

    public init(host: String = "imap.gmail.com", port: UInt16 = 993, user: String, password: String, maxAttempts: Int = 5) {
        self.init(
            user: user, password: password, maxAttempts: maxAttempts,
            baseDelay: .seconds(1), maxDelay: .seconds(60),
            pause: { try? await Task.sleep(for: $0) },
            makeConnection: { IMAPConnection(host: host, port: port) }
        )
    }

    init(
        user: String, password: String, maxAttempts: Int, baseDelay: Duration, maxDelay: Duration,
        pause: @escaping @Sendable (Duration) async -> Void, makeConnection: @escaping @Sendable () -> IMAPConnection
    ) {
        self.user = user
        self.password = password
        self.maxAttempts = max(1, maxAttempts)
        self.baseDelay = baseDelay
        self.maxDelay = maxDelay
        self.pause = pause
        self.makeConnection = makeConnection
    }

    /// The terminal error, once the server refused the credentials.
    public var terminalError: IMAPError? { terminal }

    /// A connected, authenticated connection for `role`: the existing one while it is healthy, a fresh one otherwise. Callers
    /// that arrive while a connection is being opened share that attempt.
    public func connection(for role: Role) async throws(IMAPError) -> IMAPConnection {
        if let terminal { throw terminal }
        if let existing = connections[role] {
            if await !existing.isClosed { return existing }
            connections[role] = nil
        }
        if let attempt = opening[role] { return try await Self.value(of: attempt) }
        let attempt = Task { try await self.open() }
        opening[role] = attempt
        defer { opening[role] = nil }
        let connection = try await Self.value(of: attempt)
        connections[role] = connection
        return connection
    }

    private static func value(of attempt: Task<IMAPConnection, any Error>) async throws(IMAPError) -> IMAPConnection {
        do {
            return try await attempt.value
        } catch {
            throw IMAPConnection.map(error)
        }
    }

    /// Stores a new App Password and clears the terminal error; the next call reconnects.
    public func updatePassword(_ newPassword: String) async {
        password = newPassword
        terminal = nil
        failures = 0
        await close()
    }

    /// Closes both connections. The pool can be used again afterwards.
    public func close() async {
        let open = connections
        connections = [:]
        for connection in open.values { await connection.close() }
    }

    private func open() async throws(IMAPError) -> IMAPConnection {
        var attempts = 0
        while true {
            if let terminal { throw terminal }
            if failures > 0 { await pause(backoff()) }
            let connection = makeConnection()
            do {
                try await connection.connect()
                try await connection.establishSession(user: user, password: password)
                failures = 0
                return connection
            } catch {
                await connection.close()
                if case .authenticationFailed = error {
                    terminal = error
                    throw error
                }
                failures += 1
                attempts += 1
                logger.error("imap connection attempt failed")
                if attempts >= maxAttempts { throw error }
            }
        }
    }

    /// 1 s, 2 s, 4 s ... capped.
    private func backoff() -> Duration {
        var delay = baseDelay
        for _ in 1..<max(1, failures) {
            delay = min(delay * 2, maxDelay)
        }
        return min(delay, maxDelay)
    }
}
