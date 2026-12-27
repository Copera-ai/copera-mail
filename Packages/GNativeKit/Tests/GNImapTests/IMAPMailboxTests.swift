import Foundation
@testable import GNImap
import Testing

@Suite("IMAP mailbox management and BODYSTRUCTURE")
struct IMAPMailboxTests {
    @Test func createRenameDeleteEncodeNamesAsModifiedUTF7() async throws {
        let (connection, transport) = try await connected { tag, _ in ["\(tag) OK done\r\n"] }
        try await connection.create("Caf\u{E9} & Co/Facturas")
        try await connection.rename("Caf\u{E9}", to: "Caf\u{E9}s")
        try await connection.delete("Work/Reports")
        #expect(await transport.sentText == [
            "G1 CREATE \"Caf&AOk- &- Co/Facturas\"\r\n",
            "G2 RENAME \"Caf&AOk-\" \"Caf&AOk-s\"\r\n",
            "G3 DELETE \"Work/Reports\"\r\n",
        ])
        await connection.close()
    }

    @Test func duplicateNameIsATypedError() async throws {
        let (connection, _) = try await connected { tag, _ in ["\(tag) NO [ALREADYEXISTS] Duplicate folder name Work (Failure)\r\n"] }
        await #expect(throws: IMAPMailboxError.alreadyExists) { try await connection.create("Work") }
        await connection.close()
    }

    @Test func missingAndSystemMailboxesAreTypedErrors() async throws {
        let (connection, _) = try await connected { tag, text in
            if text.contains("DELETE \"Gone\"") { return ["\(tag) NO [NONEXISTENT] Unknown Mailbox (Failure)\r\n"] }
            if text.contains("DELETE \"INBOX\"") { return ["\(tag) NO [CANNOT] Cannot delete system folder (Failure)\r\n"] }
            return ["\(tag) NO Invalid folder name (Failure)\r\n"]
        }
        await #expect(throws: IMAPMailboxError.doesNotExist) { try await connection.delete("Gone") }
        await #expect(throws: IMAPMailboxError.reserved) { try await connection.delete("INBOX") }
        await #expect(throws: IMAPMailboxError.invalidName) { try await connection.create("x") }
        await connection.close()
    }

    @Test func otherRefusalsKeepTheIMAPError() async throws {
        let (connection, _) = try await connected { tag, _ in ["\(tag) NO try later\r\n"] }
        await #expect(throws: IMAPMailboxError.imap(.commandFailed(code: nil, text: "try later"))) { try await connection.create("Work") }
        await connection.close()
    }

    // MARK: BODYSTRUCTURE

    private func hasAttachments(_ structure: String) async throws -> Bool? {
        let (connection, _) = try await connected { tag, _ in
            ["* 1 FETCH (UID 1 BODYSTRUCTURE \(structure))\r\n", "\(tag) OK done\r\n"]
        }
        let records = try await connection.uidFetch(set: "1", items: "UID BODYSTRUCTURE")
        await connection.close()
        return records.first?.hasAttachments
    }

    private let plain = "(\"TEXT\" \"PLAIN\" (\"CHARSET\" \"UTF-8\") NIL NIL \"7BIT\" 120 4 NIL NIL NIL NIL)"
    private let html = "(\"TEXT\" \"HTML\" (\"CHARSET\" \"UTF-8\") NIL NIL \"QUOTED-PRINTABLE\" 900 20 NIL NIL NIL NIL)"

    @Test func plainTextHasNoAttachment() async throws {
        #expect(try await hasAttachments(plain) == false)
    }

    @Test func notRequestedMeansUnknown() async throws {
        let (connection, _) = try await connected { tag, _ in ["* 1 FETCH (UID 1)\r\n", "\(tag) OK done\r\n"] }
        let records = try await connection.uidFetch(set: "1", items: "UID")
        #expect(records.first?.hasAttachments == nil)
        await connection.close()
    }

    @Test func mixedWithAPDFHasAnAttachment() async throws {
        let pdf = "(\"APPLICATION\" \"PDF\" (\"NAME\" \"report.pdf\") NIL NIL \"BASE64\" 5000 NIL (\"ATTACHMENT\" (\"FILENAME\" \"report.pdf\")) NIL NIL)"
        #expect(try await hasAttachments("(\(plain)\(pdf) \"MIXED\" (\"BOUNDARY\" \"b\") NIL NIL NIL)") == true)
    }

    @Test func alternativeWithoutFilesHasNone() async throws {
        #expect(try await hasAttachments("(\(plain)\(html) \"ALTERNATIVE\" (\"BOUNDARY\" \"b\") NIL NIL NIL)") == false)
    }

    @Test func relatedWithOnlyAnInlineImageHasNone() async throws {
        let image = "(\"IMAGE\" \"PNG\" (\"NAME\" \"logo.png\") \"<logo@x>\" NIL \"BASE64\" 800 NIL (\"INLINE\" (\"FILENAME\" \"logo.png\")) NIL NIL)"
        let alternative = "(\(plain)\(html) \"ALTERNATIVE\" NIL NIL NIL NIL)"
        #expect(try await hasAttachments("(\(alternative)\(image) \"RELATED\" (\"BOUNDARY\" \"r\") NIL NIL NIL)") == false)
    }

    @Test func relatedImageWithAContentIDAndNoDispositionHasNone() async throws {
        let image = "(\"IMAGE\" \"PNG\" (\"NAME\" \"image001.png\") \"<img1@x>\" NIL \"BASE64\" 800 NIL NIL NIL NIL)"
        #expect(try await hasAttachments("(\(html)\(image) \"RELATED\" (\"BOUNDARY\" \"r\") NIL NIL NIL)") == false)
    }

    @Test func aNamedImageOutsideRelatedIsAnAttachment() async throws {
        let image = "(\"IMAGE\" \"JPEG\" (\"NAME\" \"photo.jpg\") NIL NIL \"BASE64\" 800 NIL NIL NIL NIL)"
        #expect(try await hasAttachments("(\(plain)\(image) \"MIXED\" (\"BOUNDARY\" \"b\") NIL NIL NIL)") == true)
    }

    @Test func aForwardedMessageIsAnAttachment() async throws {
        let inner = "(\"TEXT\" \"PLAIN\" NIL NIL NIL \"7BIT\" 10 1 NIL NIL NIL NIL)"
        let forwarded = "(\"MESSAGE\" \"RFC822\" NIL NIL NIL \"7BIT\" 2000 (NIL NIL NIL NIL NIL NIL NIL NIL NIL NIL) \(inner) 40 NIL NIL NIL NIL)"
        #expect(try await hasAttachments("(\(plain)\(forwarded) \"MIXED\" (\"BOUNDARY\" \"b\") NIL NIL NIL)") == true)
    }

    @Test func aSignatureDoesNotCount() async throws {
        let named = "(\"APPLICATION\" \"X-PKCS7-SIGNATURE\" (\"NAME\" \"smime.p7s\") NIL NIL \"BASE64\" 700 NIL NIL NIL NIL)"
        #expect(try await hasAttachments("(\(plain)\(named) \"SIGNED\" (\"BOUNDARY\" \"b\") NIL NIL NIL)") == false)
    }
}
