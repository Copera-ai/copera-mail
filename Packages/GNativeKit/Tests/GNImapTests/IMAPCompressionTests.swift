import Foundation
@testable import GNImap
import Testing

/// Raw deflate with a sync flush after each piece, as a server's compressed stream looks (made with zlib, wbits -15).
private func bytes(hex: String) -> [UInt8] {
    var output: [UInt8] = []
    var index = hex.startIndex
    while index < hex.endIndex {
        let next = hex.index(index, offsetBy: 2)
        output.append(UInt8(hex[index..<next], radix: 16) ?? 0)
        index = next
    }
    return output
}

private enum Fixture {
    static let first = bytes(
        hex: "d2523052708df00c0e09e6e5d252305470730d71f650d008f57451305170" +
        "f371740f56d088094e4dcdd3d4e4e5723752f0f756484b2d49ce484de1e5" +
        "02000000ffff"
    )
    static let second = bytes(
        hex: "d2523045d23bfcd9eec620efa7e4e7a5f27201000000ffff"
    )
    static let firstText = "* 2 EXISTS\r\n* 1 FETCH (UID 4 FLAGS (\\Seen))\r\nG2 OK fetched\r\n"
    static let secondText = String(repeating: "* 5 EXISTS\r\n", count: 20) + "G3 OK done\r\n"
}

/// Reads back the stored deflate blocks the client writes (header 0x00, LEN, NLEN, data).
private func decodeStoredBlocks(_ bytes: [UInt8]) -> [UInt8] {
    var output: [UInt8] = []
    var index = 0
    while index + 5 <= bytes.count {
        let length = Int(bytes[index + 1]) | Int(bytes[index + 2]) << 8
        output.append(contentsOf: bytes[(index + 5)..<min(index + 5 + length, bytes.count)])
        index += 5 + length
    }
    return output
}

@Suite("IMAP compression")
struct IMAPCompressionTests {
    @Test func storedBlocksRoundTrip() throws {
        let inflater = try RawInflater()
        let small = Array("G1 UID FETCH 1:2 (UID FLAGS)\r\n".utf8)
        #expect(try inflater.inflate(IMAPDeflate.storedBlocks(small)) == small)
        // Larger than one stored block, fed in odd pieces.
        let large = (0..<150_000).map { UInt8(truncatingIfNeeded: $0 &* 31) }
        let encoded = IMAPDeflate.storedBlocks(large)
        var decoded: [UInt8] = []
        for start in stride(from: 0, to: encoded.count, by: 4093) {
            decoded.append(contentsOf: try inflater.inflate(Array(encoded[start..<min(start + 4093, encoded.count)])))
        }
        #expect(decoded == large)
    }

    @Test func storedBlockFraming() {
        #expect(IMAPDeflate.storedBlocks(Array("abc".utf8)) == [0x00, 0x03, 0x00, 0xFC, 0xFF, 0x61, 0x62, 0x63])
        #expect(IMAPDeflate.storedBlocks([]) == [0x00, 0x00, 0x00, 0xFF, 0xFF])
    }

    @Test func inflatesSyncFlushedServerStreamAtEveryChunking() throws {
        let stream = Fixture.first + Fixture.second
        for size in [1, 2, 5, 17, stream.count] {
            let inflater = try RawInflater()
            var decoded: [UInt8] = []
            for start in stride(from: 0, to: stream.count, by: size) {
                decoded.append(contentsOf: try inflater.inflate(Array(stream[start..<min(start + size, stream.count)])))
            }
            #expect(utf8String(decoded) == Fixture.firstText + Fixture.secondText, "chunk size \(size)")
        }
    }

    @Test func connectionSwitchesBothDirectionsAfterCompress() async throws {
        let phase = Box(0)
        let seen = Box<[String]>([])
        let transport = ScriptedTransport(greeting: "* OK [CAPABILITY IMAP4rev1 COMPRESS=DEFLATE] ready\r\n") { bytes in
            if phase.value == 0 {
                phase.value = 1
                // The tagged OK and the first compressed bytes arrive in the same read.
                return [Array("G1 OK DEFLATE active\r\n".utf8)]
            }
            // After COMPRESS the client sends stored deflate blocks.
            let plain = decodeStoredBlocks(bytes)
            seen.update { $0.append(utf8String(plain)) }
            return [Fixture.first]
        }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        try await connection.compress()
        #expect(await connection.isCompressed)
        let records = try await connection.uidFetch(set: "1:2", items: "UID FLAGS")
        #expect(records.map(\.uid) == [4])
        #expect(seen.value == ["G2 UID FETCH 1:2 (UID FLAGS)\r\n"])
        await connection.close()
    }

    @Test func bytesRightAfterTheCompressOKAreInflated() async throws {
        let transport = ScriptedTransport(greeting: "* OK [CAPABILITY IMAP4rev1 COMPRESS=DEFLATE] ready\r\n") { bytes in
            let text = utf8String(bytes)
            if text.hasPrefix("G1 COMPRESS") { return [Array("G1 OK DEFLATE active\r\n".utf8) + Fixture.first] }
            return []
        }
        let connection = IMAPConnection(transport: transport)
        try await connection.connect()
        try await connection.compress()
        // Fixture.first already carried a FETCH and a tagged line for a command nobody sent: the connection must have
        // inflated it without losing sync, so a later chunk of the same stream still decodes.
        await transport.push(Fixture.second)
        try await Task.sleep(for: .milliseconds(50))
        #expect(!(await connection.isClosed))
        await connection.close()
    }

    @Test func compressRequiresTheCapability() async throws {
        let (connection, _) = try await connected(greeting: "* OK [CAPABILITY IMAP4rev1] ready\r\n") { tag, _ in ["\(tag) OK\r\n"] }
        await #expect(throws: IMAPError.protocolViolation("COMPRESS=DEFLATE is not advertised")) { try await connection.compress() }
        await connection.close()
    }

    @Test func establishSessionKeepsThePlainConnectionWhenCompressionIsRefused() async throws {
        let (connection, _) = try await connected(greeting: "* OK [CAPABILITY IMAP4rev1] ready\r\n") { tag, text in
            if text.contains(" LOGIN ") { return ["\(tag) OK [CAPABILITY IMAP4rev1 COMPRESS=DEFLATE] ok\r\n"] }
            if text.contains(" CAPABILITY") { return ["* CAPABILITY IMAP4rev1 COMPRESS=DEFLATE\r\n", "\(tag) OK\r\n"] }
            if text.contains(" COMPRESS ") { return ["\(tag) NO [COMPRESSIONACTIVE] already\r\n"] }
            return ["\(tag) OK\r\n"]
        }
        try await connection.establishSession(user: "tester@example.test", password: "secret")
        #expect(!(await connection.isCompressed))
        _ = try await connection.noop()
        await connection.close()
    }
}
