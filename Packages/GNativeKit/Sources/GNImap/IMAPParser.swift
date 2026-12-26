import Foundation

/// UTF-8 text from raw bytes, falling back to Latin-1 so a stray byte never loses the whole line.
func utf8String<Bytes: Collection>(_ bytes: Bytes) -> String where Bytes.Element == UInt8 {
    String(bytes: bytes, encoding: .utf8) ?? String(String.UnicodeScalarView(bytes.map { Unicode.Scalar($0) }))
}

/// Internal parse outcome: either the buffer ends too early (`needMore`, absolute buffer length required) or the bytes are invalid.
enum IMAPParseFailure: Error {
    case needMore(Int)
    case invalid(String)
}

/// A read position over a byte buffer. Pure and value-typed: no I/O.
struct IMAPCursor {
    static let maxLiteral = 64 * 1024 * 1024
    let bytes: [UInt8]
    var pos: Int

    func peek() throws(IMAPParseFailure) -> UInt8 {
        guard pos < bytes.count else { throw .needMore(pos + 1) }
        return bytes[pos]
    }

    mutating func skipSpaces() {
        while pos < bytes.count, bytes[pos] == 0x20 { pos += 1 }
    }

    /// Reads up to a space (consumed) or a CR (left in place).
    mutating func readWord() throws(IMAPParseFailure) -> String {
        let begin = pos
        while pos < bytes.count, bytes[pos] != 0x20, bytes[pos] != 0x0D { pos += 1 }
        guard pos < bytes.count else { throw .needMore(pos + 1) }
        let word = utf8String(bytes[begin..<pos])
        if bytes[pos] == 0x20 { pos += 1 }
        return word
    }

    mutating func readRawLine() throws(IMAPParseFailure) -> String {
        var index = pos
        while index + 1 < bytes.count {
            if bytes[index] == 0x0D, bytes[index + 1] == 0x0A {
                let text = utf8String(bytes[pos..<index])
                pos = index + 2
                return text
            }
            index += 1
        }
        throw .needMore(bytes.count + 1)
    }

    mutating func expectCRLF() throws(IMAPParseFailure) {
        guard pos + 1 < bytes.count else { throw .needMore(pos + 2) }
        guard bytes[pos] == 0x0D, bytes[pos + 1] == 0x0A else { throw .invalid("expected CRLF") }
        pos += 2
    }

    mutating func parseValue() throws(IMAPParseFailure) -> IMAPValue {
        switch try peek() {
        case 0x28:
            pos += 1
            var items: [IMAPValue] = []
            while true {
                skipSpaces()
                if try peek() == 0x29 {
                    pos += 1
                    return .list(items)
                }
                items.append(try parseValue())
            }
        case 0x22: return .string(try parseQuoted())
        case 0x7B: return .string(try parseLiteral())
        default: return try parseAtom()
        }
    }

    private mutating func parseQuoted() throws(IMAPParseFailure) -> [UInt8] {
        pos += 1
        var out: [UInt8] = []
        while true {
            let byte = try peek()
            pos += 1
            if byte == 0x22 { return out }
            if byte == 0x5C {
                out.append(try peek())
                pos += 1
            } else {
                out.append(byte)
            }
        }
    }

    private mutating func parseLiteral() throws(IMAPParseFailure) -> [UInt8] {
        pos += 1
        var length = 0
        var digits = 0
        while true {
            let byte = try peek()
            guard byte >= 0x30, byte <= 0x39 else { break }
            length = length * 10 + Int(byte - 0x30)
            digits += 1
            guard length <= Self.maxLiteral else { throw .invalid("literal too large") }
            pos += 1
        }
        guard digits > 0 else { throw .invalid("empty literal size") }
        if try peek() == 0x2B { pos += 1 }
        guard try peek() == 0x7D else { throw .invalid("malformed literal marker") }
        pos += 1
        try expectCRLF()
        guard pos + length <= bytes.count else { throw .needMore(pos + length) }
        let literal = Array(bytes[pos..<(pos + length)])
        pos += length
        return literal
    }

    private mutating func parseAtom() throws(IMAPParseFailure) -> IMAPValue {
        let begin = pos
        scan: while pos < bytes.count {
            switch bytes[pos] {
            case 0x20, 0x28, 0x29, 0x22, 0x0D, 0x0A:
                break scan
            case 0x5B:
                // BODY[HEADER.FIELDS (FROM TO)]: everything up to the closing bracket belongs to the atom.
                pos += 1
                while true {
                    let byte = try peek()
                    if byte == 0x5D { break }
                    if byte == 0x0D { throw .invalid("unterminated section") }
                    pos += 1
                }
                pos += 1
            default:
                pos += 1
            }
        }
        guard pos < bytes.count else { throw .needMore(pos + 1) }
        guard pos > begin else { throw .invalid("unexpected byte") }
        let text = utf8String(bytes[begin..<pos])
        return text.uppercased() == "NIL" ? .nilValue : .atom(text)
    }

    /// Parses values up to the end of the line and consumes the CRLF.
    mutating func parseValuesToEndOfLine() throws(IMAPParseFailure) -> [IMAPValue] {
        var values: [IMAPValue] = []
        while true {
            skipSpaces()
            if try peek() == 0x0D {
                try expectCRLF()
                return values
            }
            values.append(try parseValue())
        }
    }

    mutating func parseResponse() throws(IMAPParseFailure) -> IMAPResponse {
        let first = try readWord()
        if first == "+" {
            return .continuation(try readRawLine())
        }
        if first == "*" {
            return try parseUntagged()
        }
        let statusWord = try readWord()
        guard let status = IMAPStatus(rawValue: statusWord.uppercased()) else { throw .invalid("unknown tagged status") }
        let (code, text) = Self.splitStatusText(try readRawLine())
        return .tagged(tag: first, status: status, code: code, text: text)
    }

    private mutating func parseUntagged() throws(IMAPParseFailure) -> IMAPResponse {
        let word = try readWord()
        let upper = word.uppercased()
        if let status = IMAPStatus(rawValue: upper) {
            let (code, text) = Self.splitStatusText(try readRawLine())
            return .status(status, code: code, text: text)
        }
        if let number = Int(word) {
            let keyword = try readWord().uppercased()
            let values = try parseValuesToEndOfLine()
            switch keyword {
            case "EXISTS": return .exists(number)
            case "EXPUNGE": return .expunge(number)
            case "RECENT": return .recent(number)
            case "FETCH":
                guard values.count == 1, case let .list(items) = values[0] else { throw .invalid("malformed FETCH") }
                return .fetch(try IMAPFetchData(sequence: number, items: items))
            default: return .other(keyword: keyword, values: values)
            }
        }
        let values = try parseValuesToEndOfLine()
        return try Self.interpret(keyword: upper, values: values)
    }

    private static func interpret(keyword: String, values: [IMAPValue]) throws(IMAPParseFailure) -> IMAPResponse {
        switch keyword {
        case "CAPABILITY": return .capability(values.compactMap(\.text))
        case "FLAGS": return .flags(values.first?.items?.compactMap(\.text) ?? [])
        case "SEARCH": return .search(values.compactMap { $0.text.flatMap { UInt32($0) } })
        case "LIST", "LSUB":
            guard values.count == 3, let attributes = values[0].items else { throw .invalid("malformed LIST") }
            let name = values[2].text.map(ModifiedUTF7.decode) ?? ""
            return .list(IMAPListEntry(attributes: attributes.compactMap(\.text), delimiter: values[1].text, name: name))
        case "ESEARCH": return .esearch(try parseESearch(values))
        case "STATUS": return .mailboxStatus(try parseMailboxStatus(values))
        default: return .other(keyword: keyword, values: values)
        }
    }

    private static func parseMailboxStatus(_ values: [IMAPValue]) throws(IMAPParseFailure) -> IMAPMailboxCounts {
        guard values.count == 2, let name = values[0].text, let items = values[1].items, items.count % 2 == 0 else {
            throw .invalid("malformed STATUS")
        }
        var counts = IMAPMailboxCounts(name: ModifiedUTF7.decode(name))
        var index = 0
        while index < items.count {
            let key = items[index].text?.uppercased() ?? ""
            let number = items[index + 1].text.flatMap { UInt64($0) }
            index += 2
            guard let number else { continue }
            switch key {
            case "MESSAGES": counts.messages = Int(exactly: number)
            case "RECENT": counts.recent = Int(exactly: number)
            case "UNSEEN": counts.unseen = Int(exactly: number)
            case "UIDNEXT": counts.uidNext = UInt32(exactly: number)
            case "UIDVALIDITY": counts.uidValidity = UInt32(exactly: number)
            case "HIGHESTMODSEQ": counts.highestModSeq = number
            default: break
            }
        }
        return counts
    }

    private static func parseESearch(_ values: [IMAPValue]) throws(IMAPParseFailure) -> IMAPESearch {
        var result = IMAPESearch(tag: nil, isUID: false, count: nil, min: nil, max: nil, all: [])
        var index = 0
        if let first = values.first, let items = first.items {
            if items.count >= 2, items[0].text?.uppercased() == "TAG" { result.tag = items[1].text }
            index = 1
        }
        while index < values.count {
            let name = values[index].text?.uppercased() ?? ""
            if name == "UID" {
                result.isUID = true
                index += 1
                continue
            }
            guard index + 1 < values.count, let argument = values[index + 1].text else {
                index += 1
                continue
            }
            switch name {
            case "COUNT": result.count = Int(argument)
            case "MIN": result.min = UInt32(argument)
            case "MAX": result.max = UInt32(argument)
            case "ALL": result.all = try expandSet(argument)
            default: break
            }
            index += 2
        }
        return result
    }

    static func expandSet(_ set: String) throws(IMAPParseFailure) -> [UInt32] {
        var numbers: [UInt32] = []
        for part in set.split(separator: ",") {
            let bounds = part.split(separator: ":")
            guard let low = bounds.first.flatMap({ UInt32($0) }) else { throw .invalid("malformed sequence set") }
            let high: UInt32? = bounds.count == 2 ? UInt32(bounds[1]) : low
            guard let high, high >= low, high - low < 10_000_000 else { throw .invalid("malformed sequence set") }
            numbers.append(contentsOf: low...high)
        }
        return numbers
    }

    /// Splits `[CODE args] free text` into its code and text.
    static func splitStatusText(_ raw: String) -> (IMAPResponseCode?, String) {
        var text = Substring(raw)
        if text.first == " " { text = text.dropFirst() }
        guard text.first == "[", let close = text.firstIndex(of: "]") else { return (nil, String(text)) }
        let code = IMAPResponseCode.parse(String(text[text.index(after: text.startIndex)..<close]))
        let rest = text[text.index(after: close)...].drop { $0 == " " }
        return (code, String(rest))
    }
}

/// Incremental response reader: feed it bytes as they arrive, pull complete responses out. Literals may span chunks.
public struct IMAPResponseReader: Sendable {
    private var buffer: [UInt8] = []
    private var start = 0
    private var retryAt = 0

    public init() {}

    public mutating func append(_ bytes: some Sequence<UInt8>) {
        buffer.append(contentsOf: bytes)
    }

    /// Everything received but not yet parsed, removed from the reader. Used when the stream switches to compression.
    public mutating func takeRemainder() -> [UInt8] {
        let rest = start < buffer.count ? Array(buffer[start...]) : []
        buffer.removeAll(keepingCapacity: true)
        start = 0
        retryAt = 0
        return rest
    }

    /// The next complete response, or nil when more bytes are needed. Throws `protocolViolation` for malformed input.
    public mutating func nextResponse() throws(IMAPError) -> IMAPResponse? {
        guard start < buffer.count, buffer.count >= retryAt else { return nil }
        var cursor = IMAPCursor(bytes: buffer, pos: start)
        do {
            let response = try cursor.parseResponse()
            start = cursor.pos
            retryAt = 0
            if start == buffer.count {
                buffer.removeAll(keepingCapacity: true)
                start = 0
            } else if start > 1 << 20 {
                buffer.removeFirst(start)
                start = 0
            }
            return response
        } catch {
            switch error {
            case let .needMore(length):
                retryAt = length
                return nil
            case let .invalid(message):
                throw .protocolViolation(message)
            }
        }
    }
}
