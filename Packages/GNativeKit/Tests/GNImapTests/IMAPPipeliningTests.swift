import Foundation
@testable import GNImap
import Testing

private func collect(_ stream: AsyncThrowingStream<IMAPFetchData, any Error>) async throws -> [UInt32] {
    var uids: [UInt32] = []
    for try await record in stream { uids.append(record.uid ?? 0) }
    return uids
}

@Suite("IMAP pipelining")
struct IMAPPipeliningTests {
    @Test func batchWritesEveryCommandBeforeTheFirstAnswerAndKeepsOrder() async throws {
        let received = Box(0)
        let transport = ScriptedTransport { _ in
            guard received.update({ $0 += 1; return $0 }) == 3 else { return [] }
            // Only after the third command arrived does the server answer, in order, split in awkward pieces.
            let reply = "* 1 FETCH (UID 1 FLAGS ())\r\n* 2 FETCH (UID 2 FLAGS ())\r\n" + "G1 OK done\r\n"
                + "* 3 FETCH (UID 3 FLAGS ())\r\nG2 OK done\r\n* 4 FETCH (UID 4 FLAGS ())\r\nG3 OK done\r\n"
            let all = Array(reply.utf8)
            return stride(from: 0, to: all.count, by: 7).map { Array(all[$0..<min($0 + 7, all.count)]) }
        }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        let uids = try await collect(await connection.uidFetchStream(sets: ["1:2", "3", "4"], items: "UID FLAGS", window: 3))
        #expect(uids == [1, 2, 3, 4])
        let sent = await transport.sentText
        #expect(sent == ["G1 UID FETCH 1:2 (UID FLAGS)\r\n", "G2 UID FETCH 3 (UID FLAGS)\r\n", "G3 UID FETCH 4 (UID FLAGS)\r\n"])
        await connection.close()
    }

    @Test func windowLimitsTheCommandsInFlight() async throws {
        let transport = ScriptedTransport { _ in [] }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        let stream = await connection.uidFetchStream(sets: ["1", "2", "3", "4", "5"], items: "UID", window: 2)
        let reader = Task { try await collect(stream) }
        try await Task.sleep(for: .milliseconds(80))
        #expect(await transport.sent.count == 2)
        await transport.push("* 1 FETCH (UID 1 FLAGS ())\r\nG1 OK done\r\n* 1 FETCH (UID 2 FLAGS ())\r\nG2 OK done\r\n")
        try await Task.sleep(for: .milliseconds(80))
        #expect(await transport.sent.count == 4)
        await transport.push("G3 OK done\r\nG4 OK done\r\n")
        try await Task.sleep(for: .milliseconds(80))
        #expect(await transport.sent.count == 5)
        await transport.push("* 1 FETCH (UID 5 FLAGS ())\r\nG5 OK done\r\n")
        #expect(try await reader.value == [1, 2, 5])
        await connection.close()
    }

    @Test func aFailingCommandFailsTheStream() async throws {
        let transport = ScriptedTransport { bytes in
            let tag = commandTag(bytes)
            if tag == "G2" { return chunks("G2 NO [SERVERBUG] nope\r\n") }
            return chunks("* 1 FETCH (UID 7 FLAGS ())\r\n\(tag) OK done\r\n")
        }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        var uids: [UInt32] = []
        do {
            for try await record in await connection.uidFetchStream(sets: ["1", "2", "3"], items: "UID", window: 1) {
                uids.append(record.uid ?? 0)
            }
            Issue.record("the stream should have failed")
        } catch {
            #expect((error as? IMAPError) == .commandFailed(code: .other(name: "SERVERBUG", argument: nil), text: "nope"))
        }
        #expect(uids == [7])
        await connection.close()
    }

    @Test func sequenceBatchUsesPlainFetch() async throws {
        let transport = ScriptedTransport { bytes in
            chunks("* 1 FETCH (UID 3 FLAGS ())\r\n\(commandTag(bytes)) OK done\r\n")
        }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        let uids = try await collect(await connection.fetchStream(sequenceSets: ["43501:44000"], items: "UID"))
        #expect(uids == [3])
        #expect(await transport.sentText == ["G1 FETCH 43501:44000 (UID)\r\n"])
        await connection.close()
    }

    @Test func tagsCompleteOutOfOrder() async throws {
        let received = Box(0)
        let transport = ScriptedTransport { _ in
            guard received.update({ $0 += 1; return $0 }) == 2 else { return [] }
            return chunks("G2 OK second\r\n", "G1 OK first\r\n")
        }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        async let first = connection.noop()
        try await Task.sleep(for: .milliseconds(30))
        async let second = connection.noop()
        _ = try await (first, second)
        await connection.close()
    }

    @Test func aLiteralCommandHoldsBackLaterCommandsUntilItIsComplete() async throws {
        let transport = ScriptedTransport { bytes in
            let text = utf8String(bytes)
            if text.hasSuffix("{5}\r\n") { return [] }
            if text == "hello\r\n" { return chunks("G1 OK [APPENDUID 9 42] done\r\n") }
            if text.hasPrefix("G2 NOOP") { return chunks("G2 OK done\r\n") }
            return chunks("\(commandTag(bytes)) BAD\r\n")
        }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        let appended = Task { try await connection.append(to: "INBOX", message: Data("hello".utf8)) }
        try await Task.sleep(for: .milliseconds(30))
        let noop = Task { try await connection.noop() }
        try await Task.sleep(for: .milliseconds(60))
        // The NOOP must not be written between the literal's announcement and its bytes.
        #expect(await transport.sentText == ["G1 APPEND \"INBOX\" {5}\r\n"])
        await transport.push("+ go ahead\r\n")
        let result = try await appended.value
        _ = try await noop.value
        #expect(result == IMAPAppendResult(uidValidity: 9, uid: 42))
        #expect(await transport.sentText == ["G1 APPEND \"INBOX\" {5}\r\n", "hello\r\n", "G2 NOOP\r\n"])
        await connection.close()
    }

    @Test func idleWaitsForThePipelineAndBlocksNewCommands() async throws {
        let transport = ScriptedTransport { bytes in
            let text = utf8String(bytes)
            let tag = commandTag(bytes)
            if text.hasSuffix(" IDLE\r\n") { return chunks("+ idling\r\n") }
            if text == "DONE\r\n" { return chunks("G1 OK IDLE terminated\r\n") }
            return chunks("\(tag) OK done\r\n")
        }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        let stream = try await connection.idle()
        let afterIdle = Task { try await connection.noop() }
        try await Task.sleep(for: .milliseconds(60))
        #expect(await transport.sentText == ["G1 IDLE\r\n"])
        await connection.stopIdle()
        for await _ in stream {}
        _ = try await afterIdle.value
        #expect(await transport.sentText.last == "G2 NOOP\r\n")
        await connection.close()
    }

    @Test func idleEventsRestartsBeforeTheServerCap() async throws {
        let idles = Box(0)
        let lastTag = Box("")
        let transport = ScriptedTransport { bytes in
            let text = utf8String(bytes)
            if text.hasSuffix(" IDLE\r\n") {
                let count = idles.update { $0 += 1; return $0 }
                lastTag.value = commandTag(bytes)
                return chunks("+ idling\r\n", "* \(count + 3) EXISTS\r\n")
            }
            if text == "DONE\r\n" { return chunks("\(lastTag.value) OK IDLE terminated\r\n") }
            return chunks("\(commandTag(bytes)) OK\r\n")
        }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        var events: [IMAPEvent] = []
        for try await event in await connection.idleEvents(refreshEvery: .milliseconds(80)) {
            events.append(event)
            if events.count == 2 { await connection.stopIdle() }
        }
        #expect(events == [.exists(4), .exists(5)])
        #expect(idles.value == 2)
        await connection.close()
    }
}
