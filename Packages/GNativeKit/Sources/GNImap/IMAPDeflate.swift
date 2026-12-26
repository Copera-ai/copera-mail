import Compression
import Foundation

/// Raw deflate (RFC 1951) helpers for COMPRESS=DEFLATE.
enum IMAPDeflate {
    /// Wraps `bytes` in stored (uncompressed) deflate blocks. Every block ends on a byte boundary, so the server can decode
    /// it immediately (it is what a sync flush gives). Commands are tiny, so not compressing the upstream costs nothing, and
    /// the Compression framework has no flush mode for an encoder.
    static func storedBlocks(_ bytes: [UInt8]) -> [UInt8] {
        var output: [UInt8] = []
        output.reserveCapacity(bytes.count + 5 * (bytes.count / 65535 + 1))
        var offset = 0
        repeat {
            let length = min(65535, bytes.count - offset)
            let complement = ~UInt16(length)
            output.append(0x00)
            output.append(UInt8(length & 0xFF))
            output.append(UInt8(length >> 8))
            output.append(UInt8(complement & 0xFF))
            output.append(UInt8(complement >> 8))
            output.append(contentsOf: bytes[offset..<(offset + length)])
            offset += length
        } while offset < bytes.count
        return output
    }
}

/// A streaming raw-deflate decoder over the Compression framework (`COMPRESSION_ZLIB` is raw deflate without the zlib header).
/// Not thread-safe: owned by one connection.
final class RawInflater {
    private let stream: UnsafeMutablePointer<compression_stream>
    private let scratch: UnsafeMutablePointer<UInt8>
    private let scratchSize = 64 * 1024

    init() throws(IMAPError) {
        scratch = UnsafeMutablePointer<UInt8>.allocate(capacity: scratchSize)
        stream = UnsafeMutablePointer<compression_stream>.allocate(capacity: 1)
        stream.initialize(to: compression_stream(dst_ptr: scratch, dst_size: 0, src_ptr: UnsafePointer(scratch), src_size: 0, state: nil))
        guard compression_stream_init(stream, COMPRESSION_STREAM_DECODE, COMPRESSION_ZLIB) == COMPRESSION_STATUS_OK else {
            stream.deallocate()
            scratch.deallocate()
            throw .protocolViolation("could not start the deflate decoder")
        }
    }

    deinit {
        compression_stream_destroy(stream)
        stream.deallocate()
        scratch.deallocate()
    }

    /// Decodes the next piece of the stream; a block may be split across calls.
    func inflate(_ input: [UInt8]) throws(IMAPError) -> [UInt8] {
        guard !input.isEmpty else { return [] }
        var output: [UInt8] = []
        var failed = false
        input.withUnsafeBufferPointer { source in
            guard let base = source.baseAddress else { return }
            stream.pointee.src_ptr = base
            stream.pointee.src_size = source.count
            while true {
                stream.pointee.dst_ptr = scratch
                stream.pointee.dst_size = scratchSize
                let status = compression_stream_process(stream, 0)
                let produced = scratchSize - stream.pointee.dst_size
                output.append(contentsOf: UnsafeBufferPointer(start: scratch, count: produced))
                if status == COMPRESSION_STATUS_ERROR {
                    failed = true
                    return
                }
                if status == COMPRESSION_STATUS_END || (stream.pointee.src_size == 0 && produced < scratchSize) { return }
            }
        }
        if failed { throw .protocolViolation("invalid deflate data") }
        return output
    }
}
