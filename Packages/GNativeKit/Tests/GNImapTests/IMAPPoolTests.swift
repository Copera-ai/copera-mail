import Foundation
@testable import GNImap
import Testing

private let happyCapabilities = "IMAP4rev1 IDLE ENABLE CONDSTORE X-GM-EXT-1"

/// A server that accepts LOGIN (unless `refuseLogin`) and answers everything else with OK.
private func happyScript(refuseLogin: Bool = false) -> @Sendable ([UInt8]) -> [[UInt8]] {
    { bytes in
        let text = utf8String(bytes)
        let tag = commandTag(bytes)
        if text.contains(" LOGIN ") {
            if refuseLogin { return chunks("\(tag) NO [AUTHENTICATIONFAILED] Invalid credentials (Failure)\r\n") }
            return chunks("\(tag) OK [CAPABILITY \(happyCapabilities)] logged in\r\n")
        }
        if text.contains(" CAPABILITY") { return chunks("* CAPABILITY \(happyCapabilities)\r\n", "\(tag) OK done\r\n") }
        return chunks("\(tag) OK done\r\n")
    }
}

private func makePool(
    attempts: Int = 5, pauses: Box<[Duration]> = Box([]), made: Box<Int> = Box(0),
    transport: @escaping @Sendable (Int) -> ScriptedTransport
) -> IMAPConnectionPool {
    IMAPConnectionPool(
        user: "tester@example.test", password: "secret", maxAttempts: attempts, baseDelay: .seconds(1), maxDelay: .seconds(8),
        pause: { duration in pauses.update { $0.append(duration) } },
        makeConnection: { IMAPConnection(transport: transport(made.update { $0 += 1; return $0 })) }
    )
}

@Suite("IMAP connection pool")
struct IMAPPoolTests {
    @Test func opensAnAuthenticatedConnectionAndReusesIt() async throws {
        let made = Box(0)
        let pool = makePool(made: made) { _ in ScriptedTransport(script: happyScript()) }
        let first = try await pool.connection(for: .command)
        let again = try await pool.connection(for: .command)
        #expect(first === again)
        #expect(await first.hasCapability("X-GM-EXT-1"))
        #expect(made.value == 1)
        await pool.close()
    }

    @Test func idleAndCommandUseDifferentConnections() async throws {
        let pool = makePool { _ in ScriptedTransport(script: happyScript()) }
        let command = try await pool.connection(for: .command)
        let idle = try await pool.connection(for: .idle)
        #expect(command !== idle)
        await pool.close()
    }

    @Test func concurrentCallersShareOneAttempt() async throws {
        let made = Box(0)
        let pool = makePool(made: made) { _ in ScriptedTransport(script: happyScript()) }
        async let first = pool.connection(for: .command)
        async let second = pool.connection(for: .command)
        let (one, two) = try await (first, second)
        #expect(one === two)
        #expect(made.value == 1)
        await pool.close()
    }

    @Test func aClosedConnectionIsReplaced() async throws {
        let made = Box(0)
        let pool = makePool(made: made) { _ in ScriptedTransport(script: happyScript()) }
        let first = try await pool.connection(for: .command)
        await first.close()
        let second = try await pool.connection(for: .command)
        #expect(first !== second)
        #expect(made.value == 2)
        await pool.close()
    }

    @Test func authenticationFailureIsTerminalUntilThePasswordChanges() async throws {
        let made = Box(0)
        let pool = makePool(made: made) { count in ScriptedTransport(script: happyScript(refuseLogin: count == 1)) }
        await #expect(throws: IMAPError.authenticationFailed("Invalid credentials (Failure)")) { try await pool.connection(for: .command) }
        await #expect(throws: IMAPError.authenticationFailed("Invalid credentials (Failure)")) { try await pool.connection(for: .idle) }
        #expect(made.value == 1)
        #expect(await pool.terminalError != nil)
        await pool.updatePassword("new-secret")
        #expect(await pool.terminalError == nil)
        _ = try await pool.connection(for: .command)
        #expect(made.value == 2)
        await pool.close()
    }

    @Test func transportFailuresRetryWithGrowingBackoff() async throws {
        let pauses = Box<[Duration]>([])
        let made = Box(0)
        let pool = makePool(pauses: pauses, made: made) { count in
            ScriptedTransport(startError: count < 4 ? .connection("no route") : nil, script: happyScript())
        }
        _ = try await pool.connection(for: .command)
        #expect(made.value == 4)
        #expect(pauses.value == [.seconds(1), .seconds(2), .seconds(4)])
        await pool.close()
    }

    @Test func givesUpAfterTheMaximumAttempts() async throws {
        let made = Box(0)
        let pool = makePool(attempts: 3, made: made) { _ in ScriptedTransport(startError: .connection("no route"), script: happyScript()) }
        await #expect(throws: IMAPError.connection("no route")) { try await pool.connection(for: .command) }
        #expect(made.value == 3)
        #expect(await pool.terminalError == nil)
    }
}
