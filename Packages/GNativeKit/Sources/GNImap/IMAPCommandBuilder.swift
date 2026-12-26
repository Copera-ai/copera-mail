import Foundation

/// Builds one tagged command as the chunks to send: every synchronizing literal ends a chunk, and the next chunk is only
/// sent after the server's `+` continuation request.
struct IMAPCommandBuilder {
    private enum Part {
        case text(String)
        case literal([UInt8])
    }

    private var parts: [Part]

    init(_ command: String) {
        parts = [.text(command)]
    }

    mutating func append(_ text: String) {
        parts.append(.text(text))
    }

    /// Appends a space and an astring: quoted when it is plain ASCII, a literal otherwise (UTF-8, or CR/LF/NUL inside).
    mutating func appendString(_ value: String) {
        parts.append(.text(" "))
        let plain = value.unicodeScalars.allSatisfy { $0.value >= 0x01 && $0.value <= 0x7F && $0 != "\r" && $0 != "\n" }
        if plain {
            let escaped = value.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"")
            parts.append(.text("\"" + escaped + "\""))
        } else {
            parts.append(.literal(Array(value.utf8)))
        }
    }

    /// Appends a space and a mailbox name, encoded as modified UTF-7.
    mutating func appendMailbox(_ name: String) {
        appendString(ModifiedUTF7.encode(name))
    }

    func chunks(tag: String) -> [[UInt8]] {
        var chunks: [[UInt8]] = []
        var current = Array((tag + " ").utf8)
        for part in parts {
            switch part {
            case let .text(text):
                current.append(contentsOf: text.utf8)
            case let .literal(bytes):
                current.append(contentsOf: "{\(bytes.count)}\r\n".utf8)
                chunks.append(current)
                current = bytes
            }
        }
        current.append(contentsOf: "\r\n".utf8)
        chunks.append(current)
        return chunks
    }
}
