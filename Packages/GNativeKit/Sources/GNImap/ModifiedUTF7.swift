import Foundation

/// IMAP "modified UTF-7" (RFC 3501 section 5.1.3), used for mailbox names and Gmail labels.
public enum ModifiedUTF7 {
    public static func decode(_ text: String) -> String {
        guard text.contains("&") else { return text }
        var result = ""
        var iterator = text.unicodeScalars.makeIterator()
        while let scalar = iterator.next() {
            guard scalar == "&" else {
                result.unicodeScalars.append(scalar)
                continue
            }
            var encoded = ""
            var closed = false
            while let next = iterator.next() {
                if next == "-" {
                    closed = true
                    break
                }
                encoded.unicodeScalars.append(next)
            }
            if encoded.isEmpty {
                result += "&"
            } else if let decoded = decodeRun(encoded) {
                result += decoded
            } else {
                result += "&" + encoded + (closed ? "-" : "")
            }
        }
        return result
    }

    public static func encode(_ text: String) -> String {
        var result = ""
        var run: [UInt16] = []
        func flush() {
            guard !run.isEmpty else { return }
            var bytes: [UInt8] = []
            for unit in run {
                bytes.append(UInt8(unit >> 8))
                bytes.append(UInt8(unit & 0xFF))
            }
            let base64 = Data(bytes).base64EncodedString()
                .replacingOccurrences(of: "=", with: "")
                .replacingOccurrences(of: "/", with: ",")
            result += "&" + base64 + "-"
            run.removeAll()
        }
        for scalar in text.unicodeScalars {
            if scalar.value >= 0x20, scalar.value <= 0x7E {
                flush()
                result.unicodeScalars.append(scalar)
                if scalar == "&" { result += "-" }
            } else {
                run.append(contentsOf: Array(String(scalar).utf16))
            }
        }
        flush()
        return result
    }

    private static func decodeRun(_ encoded: String) -> String? {
        var base64 = encoded.replacingOccurrences(of: ",", with: "/")
        while base64.count % 4 != 0 { base64 += "=" }
        guard let data = Data(base64Encoded: base64), data.count % 2 == 0 else { return nil }
        var units: [UInt16] = []
        var index = data.startIndex
        while index < data.endIndex {
            units.append(UInt16(data[index]) << 8 | UInt16(data[data.index(after: index)]))
            index = data.index(index, offsetBy: 2)
        }
        return String(decoding: units, as: UTF16.self)
    }
}
