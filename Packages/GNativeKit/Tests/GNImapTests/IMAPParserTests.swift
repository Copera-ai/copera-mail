import Foundation
@testable import GNImap
import Testing

private func parse(_ text: String) throws -> [IMAPResponse] {
    var reader = IMAPResponseReader()
    reader.append(Array(text.utf8))
    var out: [IMAPResponse] = []
    while let response = try reader.nextResponse() { out.append(response) }
    return out
}

private func parseOne(_ text: String) throws -> IMAPResponse {
    let all = try parse(text)
    try #require(all.count == 1)
    return all[0]
}

private func fetch(_ text: String) throws -> IMAPFetchData {
    guard case let .fetch(data) = try parseOne(text) else {
        Issue.record("not a FETCH")
        throw IMAPError.protocolViolation("not a FETCH")
    }
    return data
}

@Suite("IMAP response parser")
struct IMAPParserTests {
    @Test func greetingWithCapabilityCode() throws {
        let response = try parseOne("* OK [CAPABILITY IMAP4rev1 IDLE X-GM-EXT-1] Gimap ready\r\n")
        #expect(response == .status(.ok, code: .capability(["IMAP4rev1", "IDLE", "X-GM-EXT-1"]), text: "Gimap ready"))
    }

    @Test func taggedOK() throws {
        #expect(try parseOne("A1 OK Success\r\n") == .tagged(tag: "A1", status: .ok, code: nil, text: "Success"))
    }

    @Test func taggedNOWithAuthenticationFailed() throws {
        let response = try parseOne("G2 NO [AUTHENTICATIONFAILED] Invalid credentials (Failure)\r\n")
        #expect(response == .tagged(tag: "G2", status: .no, code: .authenticationFailed, text: "Invalid credentials (Failure)"))
    }

    @Test func taggedBADWithoutText() throws {
        #expect(try parseOne("G3 BAD\r\n") == .tagged(tag: "G3", status: .bad, code: nil, text: ""))
    }

    @Test func existsExpungeRecent() throws {
        let all = try parse("* 172 EXISTS\r\n* 3 EXPUNGE\r\n* 1 RECENT\r\n")
        #expect(all == [.exists(172), .expunge(3), .recent(1)])
    }

    @Test func capabilityList() throws {
        let response = try parseOne("* CAPABILITY IMAP4rev1 UNSELECT IDLE NAMESPACE QUOTA ID XLIST CHILDREN X-GM-EXT-1 CONDSTORE MOVE\r\n")
        guard case let .capability(names) = response else { Issue.record("not CAPABILITY"); return }
        #expect(names.count == 11)
        #expect(names.contains("X-GM-EXT-1") && names.contains("CONDSTORE"))
    }

    @Test func selectResponseCodes() throws {
        let all = try parse("""
        * OK [UIDVALIDITY 1234567] UIDs valid\r
        * OK [UIDNEXT 98765] Predicted next UID\r
        * OK [HIGHESTMODSEQ 424242]\r
        * OK [PERMANENTFLAGS (\\Answered \\Seen \\*)] Flags permitted\r
        G4 OK [READ-ONLY] EXAMINE completed\r

        """)
        #expect(all[0] == .status(.ok, code: .uidValidity(1_234_567), text: "UIDs valid"))
        #expect(all[1] == .status(.ok, code: .uidNext(98765), text: "Predicted next UID"))
        #expect(all[2] == .status(.ok, code: .highestModSeq(424_242), text: ""))
        #expect(all[3] == .status(.ok, code: .permanentFlags(["\\Answered", "\\Seen", "\\*"]), text: "Flags permitted"))
        #expect(all[4] == .tagged(tag: "G4", status: .ok, code: .readOnly, text: "EXAMINE completed"))
    }

    @Test func listWithSpecialUseAndModifiedUTF7() throws {
        let response = try parseOne("* LIST (\\HasNoChildren \\All) \"/\" \"[Gmail]/All Mail\"\r\n")
        #expect(response == .list(IMAPListEntry(attributes: ["\\HasNoChildren", "\\All"], delimiter: "/", name: "[Gmail]/All Mail")))
        guard case let .list(entry) = try parseOne("* LIST (\\HasNoChildren) \"/\" \"Caf&AOk-s\"\r\n") else { return }
        #expect(entry.name == "Caf\u{E9}s")
        #expect(!entry.has("\\All"))
    }

    @Test func listWithNilDelimiter() throws {
        guard case let .list(entry) = try parseOne("* LIST (\\Noselect) NIL Root\r\n") else { Issue.record("not LIST"); return }
        #expect(entry.delimiter == nil)
        #expect(entry.name == "Root")
        #expect(entry.has("\\noselect"))
    }

    @Test func searchResults() throws {
        #expect(try parseOne("* SEARCH 2 84 882\r\n") == .search([2, 84, 882]))
        #expect(try parseOne("* SEARCH\r\n") == .search([]))
    }

    @Test func esearch() throws {
        guard case let .esearch(entry) = try parseOne("* ESEARCH (TAG \"G7\") UID COUNT 5 MIN 1 MAX 9 ALL 1:3,7,9\r\n") else {
            Issue.record("not ESEARCH")
            return
        }
        #expect(entry.tag == "G7" && entry.isUID && entry.count == 5 && entry.min == 1 && entry.max == 9)
        #expect(entry.all == [1, 2, 3, 7, 9])
    }

    @Test func fetchUIDAndFlags() throws {
        let data = try fetch("* 12 FETCH (UID 4827 FLAGS (\\Seen $Forwarded))\r\n")
        #expect(data.sequence == 12 && data.uid == 4827)
        #expect(data.flags == ["\\Seen", "$Forwarded"])
    }

    @Test func fetchModSeqAndSize() throws {
        let data = try fetch("* 1 FETCH (UID 9 MODSEQ (918273645) RFC822.SIZE 20480)\r\n")
        #expect(data.modSeq == 918_273_645)
        #expect(data.size == 20480)
    }

    @Test func fetchGmailIdsAndHexForms() throws {
        let data = try fetch("* 7 FETCH (X-GM-MSGID 1278455344230334865 X-GM-THRID 1278455344230334865 UID 5)\r\n")
        #expect(data.gmMsgID == 1_278_455_344_230_334_865)
        #expect(data.gmThreadID == 1_278_455_344_230_334_865)
        #expect(data.gmThreadIDHex == "11bdfc5cae0c8191")
        #expect(data.gmMsgIDHex == data.gmThreadIDHex)
    }

    @Test func fetchLabelsSystemQuotedAndModifiedUTF7() throws {
        let data = try fetch("* 2 FETCH (X-GM-LABELS (\\Inbox \\Important \"Work Stuff\" Caf&AOk- \"Na&APY-ve\"))\r\n")
        #expect(data.labels == ["\\Inbox", "\\Important", "Work Stuff", "Caf\u{E9}", "Na\u{F6}ve"])
    }

    @Test func fetchEmptyLabels() throws {
        #expect(try fetch("* 2 FETCH (X-GM-LABELS ())\r\n").labels == [])
    }

    @Test func fetchInternalDateAppliesTheOffset() throws {
        let data = try fetch("* 3 FETCH (INTERNALDATE \" 7-Jul-1996 02:44:25 -0700\")\r\n")
        #expect(data.internalDate == Date(timeIntervalSince1970: 836732665))
        #expect(IMAPDate.parse("17-Jul-1996 02:44:25 +0000") == Date(timeIntervalSince1970: 837571465))
        #expect(IMAPDate.parse("garbage") == nil)
    }

    @Test func fetchHeaderLiteral() throws {
        let header = "Subject: Hello\r\nFrom: a@example.test\r\n\r\n"
        let text = "* 5 FETCH (UID 77 BODY[HEADER.FIELDS (FROM TO CC SUBJECT)] {\(header.utf8.count)}\r\n\(header))\r\n"
        let data = try fetch(text)
        #expect(data.uid == 77)
        #expect(data.headerFields == Data(header.utf8))
        #expect(data.sections["HEADER.FIELDS (FROM TO CC SUBJECT)"] == Data(header.utf8))
    }

    @Test func fetchItemsAfterALiteral() throws {
        let data = try fetch("* 5 FETCH (BODY[] {5}\r\nhello UID 8 RFC822.SIZE 5)\r\n")
        #expect(data.sections[""] == Data("hello".utf8))
        #expect(data.uid == 8 && data.size == 5)
    }

    @Test func literalWithCRLFAndParentheses() throws {
        let body = "a)\r\n(b \"c\" {3}\r\n"
        let data = try fetch("* 1 FETCH (BODY[TEXT] {\(body.utf8.count)}\r\n\(body) UID 1)\r\n")
        #expect(data.sections["TEXT"] == Data(body.utf8))
        #expect(data.uid == 1)
    }

    @Test func nonSynchronizingLiteral() throws {
        let data = try fetch("* 1 FETCH (BODY[TEXT] {3+}\r\nabc UID 2)\r\n")
        #expect(data.sections["TEXT"] == Data("abc".utf8))
    }

    @Test func nilBodyBecomesEmpty() throws {
        let data = try fetch("* 1 FETCH (UID 1 BODY[HEADER.FIELDS (SUBJECT)] NIL)\r\n")
        #expect(data.headerFields == Data())
    }

    @Test func literalSplitAtEveryBoundary() throws {
        let header = "Subject: split\r\n\r\n"
        let text = "* 5 FETCH (UID 77 BODY[HEADER.FIELDS (SUBJECT)] {\(header.utf8.count)}\r\n\(header))\r\nA1 OK done\r\n"
        let bytes = Array(text.utf8)
        for split in 1..<bytes.count {
            var reader = IMAPResponseReader()
            reader.append(bytes[..<split])
            var out: [IMAPResponse] = []
            while let response = try reader.nextResponse() { out.append(response) }
            reader.append(bytes[split...])
            while let response = try reader.nextResponse() { out.append(response) }
            #expect(out.count == 2, "split at \(split)")
            if case let .fetch(data)? = out.first { #expect(data.headerFields == Data(header.utf8), "split at \(split)") }
        }
    }

    @Test func byteByByteDelivery() throws {
        let text = "* 1 EXISTS\r\n* 1 FETCH (UID 4 X-GM-LABELS (\\Inbox \"a b\"))\r\nG1 OK ok\r\n"
        var reader = IMAPResponseReader()
        var out: [IMAPResponse] = []
        for byte in text.utf8 {
            reader.append([byte])
            while let response = try reader.nextResponse() { out.append(response) }
        }
        #expect(out.count == 3)
    }

    @Test func quotedStringEscapes() throws {
        guard case let .mailboxStatus(counts) = try parseOne("* STATUS \"a \\\"quoted\\\" \\\\ name\" (MESSAGES 3)\r\n") else {
            Issue.record("not STATUS")
            return
        }
        #expect(counts.name == "a \"quoted\" \\ name" && counts.messages == 3)
    }

    @Test func nestedLists() throws {
        guard case let .other(_, values) = try parseOne("* THING (a (b (c NIL)) \"d\") tail\r\n") else { Issue.record("not other"); return }
        #expect(values == [.list([.atom("a"), .list([.atom("b"), .list([.atom("c"), .nilValue])]), .string(Array("d".utf8))]), .atom("tail")])
    }

    @Test func continuationRequest() throws {
        #expect(try parseOne("+ idling\r\n") == .continuation("idling"))
        #expect(try parseOne("+\r\n") == .continuation(""))
    }

    @Test func byeIsAStatus() throws {
        #expect(try parseOne("* BYE [UNAVAILABLE] Server shutting down\r\n") == .status(.bye, code: .unavailable, text: "Server shutting down"))
    }

    @Test func incompleteInputWaitsInsteadOfFailing() throws {
        var reader = IMAPResponseReader()
        reader.append(Array("* 1 FETCH (UID 1".utf8))
        #expect(try reader.nextResponse() == nil)
        reader.append(Array(")\r\n".utf8))
        #expect(try reader.nextResponse() != nil)
    }

    @Test func garbageIsAProtocolViolation() {
        var reader = IMAPResponseReader()
        reader.append(Array("G1 MAYBE nope\r\n".utf8))
        #expect(throws: IMAPError.protocolViolation("unknown tagged status")) { try reader.nextResponse() }
    }

    @Test func fetchWithOddItemCountIsRejected() {
        var reader = IMAPResponseReader()
        reader.append(Array("* 1 FETCH (UID)\r\n".utf8))
        #expect(throws: IMAPError.self) { try reader.nextResponse() }
    }

    @Test func modifiedUTF7RoundTrip() {
        for name in ["Caf\u{E9}", "\u{65E5}\u{672C}\u{8A9E}", "A&B", "Plain", "\u{1F600} emoji", "x\u{E9}y\u{E8}z"] {
            #expect(ModifiedUTF7.decode(ModifiedUTF7.encode(name)) == name)
        }
        #expect(ModifiedUTF7.encode("A&B") == "A&-B")
        #expect(ModifiedUTF7.decode("&-") == "&")
        #expect(ModifiedUTF7.decode("&Jjo-") == "\u{263A}")
    }

    @Test func commandBuilderQuotesAndUsesLiterals() {
        var login = IMAPCommandBuilder("LOGIN")
        login.appendString("user@example.test")
        login.appendString("pa\"ss\\word")
        #expect(login.chunks(tag: "T1").map { utf8String($0) } == ["T1 LOGIN \"user@example.test\" \"pa\\\"ss\\\\word\"\r\n"])
        var search = IMAPCommandBuilder("UID SEARCH X-GM-RAW")
        search.appendString("caf\u{E9}")
        let chunks = search.chunks(tag: "T2").map { utf8String($0) }
        #expect(chunks == ["T2 UID SEARCH X-GM-RAW {5}\r\n", "caf\u{E9}\r\n"])
    }
}
