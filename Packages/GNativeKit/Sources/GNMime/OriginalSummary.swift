import Foundation

/// One authentication verdict (SPF, DKIM or DMARC) read from Gmail's `Authentication-Results` header.
public struct AuthVerdict: Hashable, Sendable {
    /// Upper-case result: `PASS`, `FAIL`, `SOFTFAIL`, `NEUTRAL`, `NONE`, `TEMPERROR`, `PERMERROR`...
    public var verdict: String
    /// The connecting IP (SPF).
    public var ip: String?
    /// The signing or envelope domain (DKIM `d=`, SPF `smtp.mailfrom`).
    public var domain: String?

    public init(verdict: String, ip: String? = nil, domain: String? = nil) {
        self.verdict = verdict
        self.ip = ip
        self.domain = domain
    }

    public var isPass: Bool { verdict == "PASS" }
    public var isFailure: Bool { ["FAIL", "SOFTFAIL", "TEMPERROR", "PERMERROR"].contains(verdict) }
}

/// The summary at the top of "Show Original": the headers Gmail shows plus SPF, DKIM and DMARC.
public struct OriginalSummary: Equatable, Sendable {
    public var messageID: String?
    /// The `Date` header.
    public var date: MessageDate?
    /// Seconds between the `Date` header and the top `Received` stamp; nil when either is missing or the result is negative.
    public var deliveredAfterSeconds: Int?
    public var from: String?
    public var to: String?
    public var subject: String?
    public var spf: AuthVerdict?
    public var dkim: AuthVerdict?
    public var dmarc: AuthVerdict?

    public init(
        messageID: String? = nil, date: MessageDate? = nil, deliveredAfterSeconds: Int? = nil, from: String? = nil,
        to: String? = nil, subject: String? = nil, spf: AuthVerdict? = nil, dkim: AuthVerdict? = nil, dmarc: AuthVerdict? = nil
    ) {
        self.messageID = messageID
        self.date = date
        self.deliveredAfterSeconds = deliveredAfterSeconds
        self.from = from
        self.to = to
        self.subject = subject
        self.spf = spf
        self.dkim = dkim
        self.dmarc = dmarc
    }

    /// Reads the header block of `raw`. Never fails: a field it can't read is nil.
    public static func parse(raw: Data) -> OriginalSummary {
        let bytes = [UInt8](raw)
        let headers = RawParser.readHeaders(bytes, from: 0, to: bytes.count).fields
        func text(_ name: String) -> String? {
            let values = headers.all(name).map { HeaderCodec.collapseWhitespace(HeaderCodec.decodeEncodedWords(HeaderCodec.unfold($0))) }
                .filter { !$0.isEmpty }
            return values.isEmpty ? nil : values.joined(separator: ", ")
        }
        let date = headers.first("Date").flatMap { HeaderCodec.parseDate(HeaderCodec.unfold($0)) }
        var delay: Int?
        if let date, let stamp = headers.first("Received").flatMap(receivedDate) {
            let seconds = Int(stamp.unix - date.unix)
            delay = seconds >= 0 ? seconds : nil
        }
        let from = text("From")
        let auth = AuthenticationResults.parse(headers.all("Authentication-Results"), fromDomain: from.flatMap { Mailbox.parseList($0).first?.domain })
        return OriginalSummary(
            messageID: headers.first("Message-ID").map { HeaderCodec.collapseWhitespace(HeaderCodec.unfold($0)) }.flatMap { $0.isEmpty ? nil : $0 },
            date: date, deliveredAfterSeconds: delay, from: from, to: text("To"), subject: text("Subject"),
            spf: auth.spf, dkim: auth.dkim, dmarc: auth.dmarc
        )
    }

    /// The timestamp after the last `;` of a `Received` header.
    private static func receivedDate(_ value: String) -> MessageDate? {
        guard let semicolon = value.lastIndex(of: ";") else { return nil }
        return HeaderCodec.parseDate(HeaderCodec.unfold(String(value[value.index(after: semicolon)...])))
    }
}

/// Gmail's `Authentication-Results` header (RFC 8601).
enum AuthenticationResults {
    private struct Entry {
        var method: String
        var result: String
        var comment: String
        var properties: [String: String]
    }

    static func parse(_ values: [String], fromDomain: String?) -> (spf: AuthVerdict?, dkim: AuthVerdict?, dmarc: AuthVerdict?) {
        // The topmost header added by Gmail's own servers; headers from other hops are not trusted.
        guard let value = values.first(where: isGmail) else { return (nil, nil, nil) }
        let entries = segments(HeaderCodec.unfold(value)).dropFirst().compactMap(entry)
        let spf = entries.first { $0.method == "spf" }.map { entry -> AuthVerdict in
            AuthVerdict(verdict: entry.result.uppercased(), ip: ip(in: entry.comment) ?? entry.properties["smtp.client-ip"],
                        domain: mailDomain(entry.properties["smtp.mailfrom"]))
        }
        let dmarc = entries.first { $0.method == "dmarc" }.map { AuthVerdict(verdict: $0.result.uppercased()) }
        return (spf, dkim(entries.filter { $0.method == "dkim" }, fromDomain: fromDomain), dmarc)
    }

    private static func isGmail(_ value: String) -> Bool {
        let id = HeaderCodec.unfold(value).split(separator: ";", maxSplits: 1).first.map { $0.trimmingCharacters(in: .whitespaces).lowercased() } ?? ""
        return id.hasPrefix("mx.google.com")
    }

    /// With several signatures: an aligned pass, then any pass, then the first one.
    private static func dkim(_ entries: [Entry], fromDomain: String?) -> AuthVerdict? {
        let verdicts = entries.map { entry in
            AuthVerdict(verdict: entry.result.uppercased(), domain: mailDomain(entry.properties["header.d"] ?? entry.properties["header.i"]))
        }
        let passes = verdicts.filter(\.isPass)
        if let fromDomain = fromDomain?.lowercased(),
           let aligned = passes.first(where: { verdict in
               guard let domain = verdict.domain?.lowercased() else { return false }
               return domain == fromDomain || fromDomain.hasSuffix("." + domain) || domain.hasSuffix("." + fromDomain)
           }) {
            return aligned
        }
        return passes.first ?? verdicts.first
    }

    /// Splits at `;` outside comments and quotes.
    private static func segments(_ value: String) -> [String] {
        var result: [String] = []
        var current = ""
        var depth = 0
        var quoted = false
        for character in value {
            if quoted {
                if character == "\"" { quoted = false }
            } else if character == "\"" {
                quoted = true
            } else if character == "(" {
                depth += 1
            } else if character == ")" {
                depth = max(0, depth - 1)
            } else if character == ";", depth == 0 {
                result.append(current)
                current = ""
                continue
            }
            current.append(character)
        }
        result.append(current)
        return result
    }

    /// `method=result (comment) key=value ...`
    private static func entry(_ segment: String) -> Entry? {
        var body = ""
        var comment = ""
        var depth = 0
        for character in segment {
            if character == "(" {
                depth += 1
                if depth > 1 { comment.append(character) }
            } else if character == ")" && depth > 0 {
                depth -= 1
                if depth > 0 { comment.append(character) } else { comment.append(" ") }
            } else if depth > 0 {
                comment.append(character)
            } else {
                body.append(character)
            }
        }
        let tokens = body.split(whereSeparator: { $0.isWhitespace }).map(String.init)
        guard let first = tokens.first, let equals = first.firstIndex(of: "=") else { return nil }
        let method = first[..<equals].lowercased()
        let result = first[first.index(after: equals)...].lowercased()
        guard !method.isEmpty, !result.isEmpty else { return nil }
        var properties: [String: String] = [:]
        for token in tokens.dropFirst() {
            guard let split = token.firstIndex(of: "=") else { continue }
            let key = token[..<split].lowercased()
            if properties[key] == nil { properties[key] = String(token[token.index(after: split)...]).trimmingCharacters(in: CharacterSet(charactersIn: "\"")) }
        }
        return Entry(method: method, result: result, comment: comment, properties: properties)
    }

    /// The first IPv4 or IPv6 literal in an SPF comment, e.g. "domain of a@example.com designates 192.0.2.41 as permitted sender".
    private static func ip(in comment: String) -> String? {
        let allowed = Set("0123456789abcdefABCDEF.:")
        for word in comment.split(whereSeparator: { $0.isWhitespace }) {
            let token = word.trimmingCharacters(in: CharacterSet(charactersIn: "[](),;"))
            guard !token.isEmpty, token.allSatisfy({ allowed.contains($0) }) else { continue }
            let dots = token.filter { $0 == "." }.count
            let colons = token.filter { $0 == ":" }.count
            if (dots == 3 && colons == 0 && token.allSatisfy { $0.isNumber || $0 == "." }) || colons >= 2 { return token }
        }
        return nil
    }

    /// `user@example.com`, `@example.com` or `example.com` to `example.com`.
    private static func mailDomain(_ value: String?) -> String? {
        guard var value, !value.isEmpty else { return nil }
        if let at = value.lastIndex(of: "@") { value = String(value[value.index(after: at)...]) }
        return value.isEmpty ? nil : value.lowercased()
    }
}
