import Foundation
@testable import GNImap
import Testing

@Suite("IMAP write commands")
struct IMAPCommandTests {
    @Test func storeFlagsSilent() async throws {
        let (connection, transport) = try await connected { tag, _ in ["\(tag) OK done\r\n"] }
        try await connection.uidStore(set: "1:3,7", mode: .add, flags: ["\\Seen", "$Forwarded"])
        try await connection.uidStore(set: "9", mode: .remove, flags: ["\\Flagged"])
        #expect(await transport.sentText == [
            "G1 UID STORE 1:3,7 +FLAGS.SILENT (\\Seen $Forwarded)\r\n",
            "G2 UID STORE 9 -FLAGS.SILENT (\\Flagged)\r\n",
        ])
        await connection.close()
    }

    @Test func storeWithoutSilentReturnsTheUpdatedRecords() async throws {
        let (connection, _) = try await connected { tag, _ in ["* 4 FETCH (UID 9 FLAGS (\\Seen))\r\n", "\(tag) OK done\r\n"] }
        let records = try await connection.uidStore(set: "9", mode: .replace, flags: ["\\Seen"], silent: false)
        #expect(records.map(\.uid) == [9] && records.first?.flags == ["\\Seen"])
        await connection.close()
    }

    @Test func storeLabelsUsesAtomsForSystemLabelsAndQuotedUTF7ForTheRest() async throws {
        let (connection, transport) = try await connected { tag, _ in ["\(tag) OK done\r\n"] }
        try await connection.uidStoreLabels(set: "5", mode: .remove, labels: ["\\Inbox", "Caf\u{E9} \"x\""])
        try await connection.uidStoreLabels(set: "5", mode: .add, labels: ["Work"])
        #expect(await transport.sentText == [
            "G1 UID STORE 5 -X-GM-LABELS.SILENT (\\Inbox \"Caf&AOk- \\\"x\\\"\")\r\n",
            "G2 UID STORE 5 +X-GM-LABELS.SILENT (\"Work\")\r\n",
        ])
        await connection.close()
    }

    @Test func invalidInputIsRejectedBeforeItReachesTheWire() async throws {
        let (connection, transport) = try await connected { tag, _ in ["\(tag) OK done\r\n"] }
        await #expect(throws: IMAPError.protocolViolation("invalid flag")) {
            try await connection.uidStore(set: "1", mode: .add, flags: ["\\Seen) (X"])
        }
        await #expect(throws: IMAPError.protocolViolation("invalid UID set")) {
            try await connection.uidStore(set: "1 ALL", mode: .add, flags: ["\\Seen"])
        }
        #expect(await transport.sent.isEmpty)
        await connection.close()
    }

    @Test func moveReturnsTheCopyUIDMapping() async throws {
        let (connection, transport) = try await connected { tag, _ in
            ["* OK [COPYUID 7 4,5 40:41] Moved\r\n", "* 2 EXPUNGE\r\n", "* 1 EXPUNGE\r\n", "\(tag) OK done\r\n"]
        }
        let result = try await connection.uidMove(set: "4:5", to: "[Gmail]/Trash")
        #expect(result == IMAPMoveResult(uidValidity: 7, sourceUIDs: [4, 5], destinationUIDs: [40, 41]))
        #expect(await transport.sentText == ["G1 UID MOVE 4:5 \"[Gmail]/Trash\"\r\n"])
        await connection.close()
    }

    @Test func moveWithTheCodeOnTheTaggedLine() async throws {
        let (connection, _) = try await connected { tag, _ in ["\(tag) OK [COPYUID 7 4 99] done\r\n"] }
        let result = try await connection.uidMove(set: "4", to: "Archive")
        #expect(result.destinationUIDs == [99])
        await connection.close()
    }

    @Test func appendSendsFlagsDateAndTheLiteralAndParsesAppendUID() async throws {
        let (connection, transport) = try await connected { _, text in
            if text.hasSuffix("}\r\n") { return ["+ go\r\n"] }
            return ["G1 OK [APPENDUID 55 1201] APPEND completed\r\n"]
        }
        let message = Data("Subject: Hi\r\n\r\nBody\r\n".utf8)
        let result = try await connection.append(
            to: "[Gmail]/Drafts", message: message, flags: ["\\Draft", "\\Seen"], date: Date(timeIntervalSince1970: 0)
        )
        #expect(result == IMAPAppendResult(uidValidity: 55, uid: 1201))
        let sent = await transport.sentText
        #expect(sent.first == "G1 APPEND \"[Gmail]/Drafts\" (\\Draft \\Seen) \"01-Jan-1970 00:00:00 +0000\" {\(message.count)}\r\n")
        #expect(sent.last == "Subject: Hi\r\n\r\nBody\r\n\r\n")
        await connection.close()
    }

    @Test func appendWithoutUIDPlusReportsNoUID() async throws {
        let (connection, _) = try await connected { _, text in text.hasSuffix("}\r\n") ? ["+ go\r\n"] : ["G1 OK done\r\n"] }
        let result = try await connection.append(to: "INBOX", message: Data("x".utf8))
        #expect(result == IMAPAppendResult(uidValidity: nil, uid: nil))
        await connection.close()
    }

    @Test func appendRefusedWithoutAContinuationFailsCleanly() async throws {
        let (connection, _) = try await connected { tag, _ in ["\(tag) NO [TRYCREATE] no such mailbox\r\n"] }
        await #expect(throws: IMAPError.commandFailed(code: .other(name: "TRYCREATE", argument: nil), text: "no such mailbox")) {
            _ = try await connection.append(to: "Nope", message: Data("x".utf8))
        }
        // The connection stays usable: the failed literal did not block the write queue.
        _ = try? await connection.noop()
        await connection.close()
    }

    @Test func expungeReturnsTheSequenceNumbers() async throws {
        let (connection, transport) = try await connected { tag, _ in ["* 3 EXPUNGE\r\n", "* 2 EXPUNGE\r\n", "\(tag) OK done\r\n"] }
        #expect(try await connection.uidExpunge(set: "10:11") == [3, 2])
        #expect(await transport.sentText == ["G1 UID EXPUNGE 10:11\r\n"])
        await connection.close()
    }

    @Test func statusParsesTheCounters() async throws {
        let (connection, transport) = try await connected { tag, _ in
            ["* STATUS \"INBOX\" (MESSAGES 3 UIDNEXT 9 UIDVALIDITY 55 HIGHESTMODSEQ 77 UNSEEN 1)\r\n", "\(tag) OK done\r\n"]
        }
        let counts = try await connection.status("INBOX", items: ["MESSAGES", "UIDNEXT", "UIDVALIDITY", "HIGHESTMODSEQ", "UNSEEN"])
        #expect(counts.messages == 3 && counts.uidNext == 9 && counts.uidValidity == 55 && counts.highestModSeq == 77 && counts.unseen == 1)
        #expect(await transport.sentText == ["G1 STATUS \"INBOX\" (MESSAGES UIDNEXT UIDVALIDITY HIGHESTMODSEQ UNSEEN)\r\n"])
        await connection.close()
    }

    @Test func esearchAllReturnsExpandedUIDs() async throws {
        let (connection, transport) = try await connected { tag, _ in ["* ESEARCH (TAG \"\(tag)\") UID ALL 1:3,7\r\n", "\(tag) OK done\r\n"] }
        #expect(try await connection.uidSearchAll() == [1, 2, 3, 7])
        #expect(await transport.sentText == ["G1 UID SEARCH RETURN (ALL) ALL\r\n"])
        await connection.close()
    }

    @Test func noopSurfacesUnsolicitedEvents() async throws {
        let (connection, _) = try await connected { tag, _ in ["* 12 EXISTS\r\n", "\(tag) OK done\r\n"] }
        #expect(try await connection.noop() == [.exists(12)])
        await connection.close()
    }

    @Test func selectAsksForCondstoreWhenAdvertised() async throws {
        let (connection, transport) = try await connected { tag, _ in
            ["* 1 EXISTS\r\n", "* OK [HIGHESTMODSEQ 500] m\r\n", "\(tag) OK [READ-ONLY] done\r\n"]
        }
        let status = try await connection.select("INBOX", readOnly: true)
        #expect(status.highestModSeq == 500)
        #expect(await transport.sentText == ["G1 EXAMINE \"INBOX\" (CONDSTORE)\r\n"])
        await connection.close()
    }

    @Test func selectWithoutCondstoreStaysPlain() async throws {
        let (connection, transport) = try await connected(greeting: "* OK [CAPABILITY IMAP4rev1] ready\r\n") { tag, _ in ["\(tag) OK done\r\n"] }
        _ = try await connection.select("INBOX")
        #expect(await transport.sentText == ["G1 SELECT \"INBOX\"\r\n"])
        await connection.close()
    }

    @Test func establishSessionRereadsCapabilitiesAndEnablesCondstore() async throws {
        let (connection, transport) = try await connected(greeting: "* OK [CAPABILITY IMAP4rev1] ready\r\n") { tag, text in
            if text.contains(" LOGIN ") { return ["\(tag) OK [CAPABILITY IMAP4rev1] logged in\r\n"] }
            if text.contains(" CAPABILITY") { return ["* CAPABILITY IMAP4rev1 ENABLE CONDSTORE X-GM-EXT-1\r\n", "\(tag) OK done\r\n"] }
            return ["\(tag) OK done\r\n"]
        }
        try await connection.establishSession(user: "tester@example.test", password: "secret")
        #expect(await connection.hasCapability("x-gm-ext-1"))
        let sent = await transport.sentText
        #expect(sent.count == 3 && sent[1] == "G2 CAPABILITY\r\n" && sent[2] == "G3 ENABLE CONDSTORE\r\n")
        await connection.close()
    }

    @Test func uidSetHelpers() {
        #expect(IMAPUIDSet.string(for: [10, 1, 2, 3, 7, 9, 3]) == "1:3,7,9:10")
        #expect(IMAPUIDSet.string(for: [UInt32]()) == "")
        #expect(IMAPUIDSet.chunks(of: [1, 2, 3, 5, 6], size: 2) == ["1:2", "3,5", "6"])
    }

    @Test func parserReadsAppendUIDCopyUIDAndStatus() throws {
        var reader = IMAPResponseReader()
        reader.append(Array("G1 OK [APPENDUID 5 9] ok\r\n* OK [COPYUID 3 1:2 10,11] ok\r\n* STATUS Work (MESSAGES 2)\r\n".utf8))
        guard case let .tagged(_, _, code, _)? = try reader.nextResponse() else { Issue.record("not tagged"); return }
        #expect(code == .appendUID(validity: 5, uid: 9))
        guard case let .status(_, code2, _)? = try reader.nextResponse() else { Issue.record("not a status"); return }
        #expect(code2 == .copyUID(validity: 3, source: [1, 2], destination: [10, 11]))
        guard case let .mailboxStatus(counts)? = try reader.nextResponse() else { Issue.record("not a STATUS"); return }
        #expect(counts.name == "Work" && counts.messages == 2)
    }

    @Test func readerHandsOverUnparsedBytes() throws {
        var reader = IMAPResponseReader()
        reader.append(Array("G1 OK done\r\nrest-of-stream".utf8))
        #expect(try reader.nextResponse() != nil)
        #expect(utf8String(reader.takeRemainder()) == "rest-of-stream")
        #expect(reader.takeRemainder().isEmpty)
    }
}
