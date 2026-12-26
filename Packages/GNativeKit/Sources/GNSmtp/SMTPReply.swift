import Foundation

/// One (possibly multi-line) server reply.
public struct SMTPReply: Sendable, Equatable {
    public var code: Int
    public var lines: [String]

    public var text: String { lines.joined(separator: " ") }
    public var isPositive: Bool { (200..<300).contains(code) }
    public var isIntermediate: Bool { (300..<400).contains(code) }
}

/// Incremental reply reader: feed bytes, pull complete replies out. `250-line` continues, `250 line` ends.
struct SMTPReplyReader {
    private var buffer: [UInt8] = []
    private var lines: [String] = []
    private var code: Int?

    mutating func append(_ bytes: [UInt8]) {
        buffer.append(contentsOf: bytes)
    }

    mutating func nextReply() throws(SMTPError) -> SMTPReply? {
        while let newline = buffer.firstIndex(of: 0x0A) {
            var end = newline
            if end > buffer.startIndex, buffer[end - 1] == 0x0D { end -= 1 }
            let line = String(bytes: buffer[buffer.startIndex..<end], encoding: .utf8) ?? ""
            buffer.removeSubrange(buffer.startIndex...newline)
            guard line.utf8.count >= 3, let lineCode = Int(line.prefix(3)), (200..<600).contains(lineCode) else {
                throw .protocolViolation("malformed reply line")
            }
            if let code, code != lineCode { throw .protocolViolation("reply code changed inside a multi-line reply") }
            code = lineCode
            let separator = line.dropFirst(3).first
            guard separator == nil || separator == " " || separator == "-" else { throw .protocolViolation("malformed reply line") }
            lines.append(String(line.dropFirst(4)))
            if lines.count > 1000 { throw .protocolViolation("reply too long") }
            if separator != "-" {
                let reply = SMTPReply(code: lineCode, lines: lines)
                lines = []
                code = nil
                return reply
            }
        }
        return nil
    }
}

/// Dot-stuffing and line-ending normalization for the DATA phase.
enum SMTPDataEncoder {
    /// Bare LF becomes CRLF, a leading dot is doubled, a missing final CRLF is added, then the `.` terminator line follows.
    static func encode(_ message: Data) -> [UInt8] {
        var output: [UInt8] = []
        output.reserveCapacity(message.count + message.count / 64 + 8)
        var atLineStart = true
        var previous: UInt8 = 0
        for byte in message {
            if byte == 0x0A, previous != 0x0D { output.append(0x0D) }
            if atLineStart, byte == 0x2E { output.append(0x2E) }
            output.append(byte)
            atLineStart = byte == 0x0A
            previous = byte
        }
        if !atLineStart || output.isEmpty { output.append(contentsOf: [0x0D, 0x0A]) }
        output.append(contentsOf: Array(".\r\n".utf8))
        return output
    }
}
