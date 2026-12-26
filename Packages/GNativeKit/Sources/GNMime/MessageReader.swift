import Foundation

/// Entry points for reading messages (RFC 5322 bytes).
public enum MessageReader {
    /// Reads RFC 5322 bytes.
    public static func parseRaw(_ raw: [UInt8]) throws -> MessageContent {
        guard !raw.isEmpty else { throw MimeError.notAMessage }
        let (headers, root) = try RawParser.parse(raw)
        return build(headers: parseHeaders(headers), root: root)
    }

    /// The bytes of one part (transfer encoding undone, charset intact). `message/rfc822` returns the nested message.
    public static func extractPart(_ raw: [UInt8], partID: String) throws -> [UInt8] {
        try RawParser.extract(raw, partID: partID)
    }

    static func build(headers: MessageHeaders, root: Part) -> MessageContent {
        var content = MessageContent()
        content.headers = headers
        let classified = classify(root)
        content.text = classified.text
        content.html = classified.html
        content.inlineImages = classified.inlineImages
        content.attachments = classified.attachments
        content.calendars = classified.calendars
        return content
    }

    // MARK: - Headers

    static func parseHeaders(_ fields: HeaderFields) -> MessageHeaders {
        var headers = MessageHeaders()
        headers.messageID = fields.first("Message-ID").flatMap { ids($0).first }
        headers.inReplyTo = fields.first("In-Reply-To").map(ids) ?? []
        headers.references = fields.all("References").flatMap(ids)
        headers.subject = fields.first("Subject").map { HeaderCodec.collapseWhitespace(HeaderCodec.decodeEncodedWords(HeaderCodec.unfold($0))) }
        headers.from = mailboxes(fields, "From")
        headers.sender = mailboxes(fields, "Sender")
        headers.replyTo = mailboxes(fields, "Reply-To")
        headers.to = mailboxes(fields, "To")
        headers.cc = mailboxes(fields, "Cc")
        headers.bcc = mailboxes(fields, "Bcc")
        headers.date = fields.first("Date").flatMap { HeaderCodec.parseDate(HeaderCodec.unfold($0)) }
        headers.listID = fields.first("List-Id").map { HeaderCodec.collapseWhitespace(HeaderCodec.unfold($0)) }
        headers.listUnsubscribe = fields.first("List-Unsubscribe").map { HeaderCodec.collapseWhitespace(HeaderCodec.unfold($0)) }
        headers.listUnsubscribePost = fields.first("List-Unsubscribe-Post").map { HeaderCodec.collapseWhitespace(HeaderCodec.unfold($0)) }
        return headers
    }

    private static func mailboxes(_ fields: HeaderFields, _ name: String) -> [Mailbox] {
        fields.all(name).flatMap { Mailbox.parseList(HeaderCodec.unfold($0)) }
    }

    /// Message ids in `<a@b> <c@d>` (brackets removed).
    static func ids(_ value: String) -> [String] {
        var out: [String] = []
        var rest = Substring(value)
        while let open = rest.firstIndex(of: "<"), let close = rest[open...].firstIndex(of: ">") {
            let id = rest[rest.index(after: open)..<close].trimmingCharacters(in: .whitespaces)
            if !id.isEmpty { out.append(id) }
            rest = rest[rest.index(after: close)...]
        }
        if out.isEmpty {
            out = value.split(whereSeparator: { $0 == " " || $0 == "\t" || $0 == "," }).map(String.init).filter { $0.contains("@") }
        }
        return out
    }
}
