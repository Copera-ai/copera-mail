import Foundation
@testable import GNMime
import Testing

@Suite("GNMime read (raw)")
struct ReadRawTests {
    @Test func plainTextMessage() throws {
        let message = try Fixtures.parse("plain.eml")
        #expect(message.subject == "Plain greeting")
        #expect(try #require(message.text).contains("Just checking in about lunch"))
        #expect(message.html == nil)
        #expect(message.attachments.isEmpty)
        #expect(message.inlineImages.isEmpty)
        #expect(message.calendars.isEmpty)

        let headers = message.headers
        #expect(headers.messageID == "plain-1@example.org")
        #expect(headers.from[0].name == "Ana Beltrão")
        #expect(headers.from[0].address == "ana@example.org")
        #expect(headers.to[0].address == "sam@example.com")
        let date = try #require(headers.date)
        #expect(date.unix == 1_696_354_200)
        #expect(date.offsetMinutes == -180)
    }

    @Test func alternativeWithEncodedHeadersAndQuotedPrintable() throws {
        let message = try Fixtures.parse("alternative_pt.eml")
        let headers = message.headers
        #expect(message.subject == "Reunião de planejamento")
        #expect(headers.from[0].name == "Ana Beltrão")
        #expect(headers.to.count == 2)
        #expect(headers.to[1].name == "José Silva")
        #expect(headers.to[1].address == "jose@example.net")
        #expect(headers.cc[0].address == "carol@example.net")
        #expect(headers.replyTo[0].address == "replies@example.org")
        #expect(headers.inReplyTo == ["thread-0@example.org"])
        #expect(headers.references == ["thread-0@example.org", "thread-1@example.org"])

        #expect(try #require(message.text).contains("A reunião de planejamento será na sexta às 15h. Ação necessária"))
        #expect(try #require(message.html).contains("<b>sexta</b> às 15h"))
        #expect(message.attachments.isEmpty)
    }

    @Test func inlineImagesAreTheOnesTheHTMLReferences() throws {
        let message = try Fixtures.parse("related_cid.eml")
        #expect(try #require(message.html).contains("cid:logo123@example.org"))
        #expect(try #require(message.text).contains("[image: Logo]"))

        #expect(message.inlineImages.count == 1)
        let logo = message.inlineImages[0]
        #expect(logo.contentID == "logo123@example.org")
        #expect(logo.contentType == "image/png")
        #expect(logo.filename == "logo.png")
        #expect(logo.partID == "1.1")
        #expect(logo.data.starts(with: Fixtures.pngMagic))
        #expect(logo.size == logo.data.count)
        #expect(message.inlineImage(contentID: "<LOGO123@example.org>")?.partID == "1.1")

        // The one nobody references is a plain attachment (with its Content-ID kept).
        #expect(message.attachments.count == 1)
        let unused = message.attachments[0]
        #expect(unused.filename == "unused.png")
        #expect(unused.contentID == "unused456@example.org")
        #expect(unused.partID == "1.2")
        #expect(unused.disposition == .inline)
    }

    @Test func attachmentMetadataNamesTypesSizesAndPartIDs() throws {
        let raw = try Fixtures.data("attachments.eml")
        let message = try MessageReader.parseRaw(raw)
        #expect(message.text?.trimmingCharacters(in: .whitespacesAndNewlines) == "Please see the attached files.")
        #expect(try #require(message.html).contains("<div dir=\"ltr\">Please see"))
        #expect(message.inlineImages.isEmpty)

        let attachments = message.attachments
        #expect(attachments.count == 3)

        let pdf = attachments[0]
        #expect(pdf.filename == "report.pdf")
        #expect(pdf.contentType == "application/pdf")
        #expect(pdf.partID == "1")
        #expect(pdf.disposition == .attachment)
        let pdfBytes = try MessageReader.extractPart(raw, partID: pdf.partID)
        #expect(pdfBytes.starts(with: "%PDF-1.4"))
        #expect(pdf.size == pdfBytes.count)

        // ISO-8859-1 text: the size is that of the original bytes, and extraction returns those bytes.
        let notes = attachments[1]
        #expect(notes.filename == "notas.txt")
        #expect(notes.contentType == "text/plain")
        #expect(notes.partID == "2")
        let notesBytes = try MessageReader.extractPart(raw, partID: notes.partID)
        #expect(notes.size == notesBytes.count)
        #expect(notesBytes.contains(0xE7))
        #expect(String(validating: notesBytes, as: UTF8.self) == nil)

        // RFC 2231 / RFC 2047 name.
        let photo = attachments[2]
        #expect(photo.filename == "relatório final.png")
        #expect(photo.contentType == "image/png")
        #expect(try MessageReader.extractPart(raw, partID: "3").starts(with: Fixtures.pngMagic))
    }

    @Test func charsetsAreDecoded() throws {
        let latin1 = try Fixtures.parse("latin1.eml").text?.trimmingCharacters(in: .whitespacesAndNewlines)
        #expect(latin1 == "Olá, ação! Reunião às 15h - não falte.")
        let windows = try Fixtures.parse("windows1252.eml").text?.trimmingCharacters(in: .whitespacesAndNewlines)
        #expect(windows == "\u{201c}Smart quotes\u{201d} and a price: 5\u{20ac}")
        let sjis = try Fixtures.parse("shift_jis.eml")
        #expect(sjis.text?.trimmingCharacters(in: .whitespacesAndNewlines) == "こんにちは、世界。会議は金曜日です。")
        #expect(sjis.subject == "こんにちは")
        #expect(try Fixtures.parse("utf16.eml").text?.trimmingCharacters(in: .whitespacesAndNewlines) == "Hello, ☃ and åäö")
    }

    @Test func calendarInviteParts() throws {
        let message = try Fixtures.parse("calendar_invite.eml")
        #expect(message.calendars.count == 1)
        let invite = message.calendars[0]
        #expect(invite.method == "REQUEST")
        #expect(invite.partID == "0.2")
        #expect(invite.text.contains("SUMMARY:Planning meeting"))
        #expect(invite.text.contains("ORGANIZER;CN=Ana Beltrão"))
        #expect(invite.text.contains("METHOD:REQUEST"))
        // The inline invite is not an attachment; the invite.ics that comes with it is.
        #expect(message.attachments.count == 1)
        #expect(message.attachments[0].filename == "invite.ics")
        #expect(message.attachments[0].contentType == "application/ics")
        #expect(try #require(message.html).contains("<b>Planning meeting</b>"))
    }

    @Test func forwardedMessageIsAnAttachmentThatCanBeExtracted() throws {
        let raw = try Fixtures.data("forwarded_message.eml")
        let message = try MessageReader.parseRaw(raw)
        #expect(message.text?.trimmingCharacters(in: .whitespacesAndNewlines) == "FYI, see the attached message.")
        #expect(message.attachments.count == 1)
        let attached = message.attachments[0]
        #expect(attached.contentType == "message/rfc822")
        #expect(attached.filename == "Original subject.eml")
        let inner = try MessageReader.parseRaw(MessageReader.extractPart(raw, partID: attached.partID))
        #expect(inner.subject == "Original subject")
        #expect(try #require(inner.text).contains("The original message body."))
    }

    @Test func htmlOnlyMessageDerivesItsPlainText() throws {
        let message = try Fixtures.parse("html_only.eml")
        #expect(message.text == nil)
        #expect(try #require(message.html).contains("<p>Big <b>sale</b> today &amp; tomorrow!</p>"))
        #expect(message.plainText == "Big sale today & tomorrow!\n\nCafé discounts.")
    }

    @Test func brokenMIMEIsReadAsWellAsPossible() throws {
        let message = try Fixtures.parse("malformed.eml")
        #expect(try #require(message.text).contains("The first part is fine."))
        #expect(try #require(message.html).contains("The second part never ends"))
    }

    @Test func errorsAreTyped() throws {
        #expect(throws: MimeError.notAMessage) { try MessageReader.parseRaw([]) }
        #expect(throws: MimeError.notAMessage) { try MessageReader.parseRaw(bytes("hello world")) }
        let raw = try Fixtures.data("attachments.eml")
        for part in ["9", "x", "1.0", "0.9", "-1", "0.0.0", "1.", ".1", "0", ""] {
            #expect(throws: MimeError.partNotFound(part), "part \(part)") { try MessageReader.extractPart(raw, partID: part) }
        }
    }
}
