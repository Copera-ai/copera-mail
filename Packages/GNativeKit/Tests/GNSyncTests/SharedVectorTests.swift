import Foundation
@testable import GNImap
@testable import GNSync
import Testing

/// Cross-platform vectors in `shared/vectors`, read by the Windows test suite too.
enum Vectors {
    struct IDCase: Decodable, Sendable {
        let name: String
        let gmMsgId: String
        let gmThrId: String
        let messageId: String
        let threadId: String
    }

    struct LabelCase: Decodable, Sendable {
        let name: String
        let labels: [String]
        let flags: [String]
        let expect: [String]
    }

    struct IMAPIDs: Decodable, Sendable {
        let ids: [IDCase]
        let labels: [LabelCase]
    }

    struct StructureCase: Decodable, Sendable {
        let name: String
        let structure: String
        let hasAttachments: Bool
    }

    struct BodyStructures: Decodable, Sendable {
        let cases: [StructureCase]
    }

    /// Repository root: this file lives in Packages/GNativeKit/Tests/GNSyncTests.
    static let root = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        .deletingLastPathComponent().deletingLastPathComponent()

    static func load<T: Decodable>(_ name: String, as type: T.Type) throws -> T {
        let url = root.appendingPathComponent("shared/vectors/\(name).json")
        return try JSONDecoder().decode(T.self, from: Data(contentsOf: url))
    }

    static let ids = Result { try load("imap-ids", as: IMAPIDs.self) }
    static let structures = Result { try load("bodystructure", as: BodyStructures.self) }
}

@Suite("Shared vectors")
struct SharedVectorTests {
    @Test(arguments: try Vectors.ids.get().ids)
    func idsMapToLowercaseHex(_ vector: Vectors.IDCase) throws {
        let msg = try #require(UInt64(vector.gmMsgId))
        let thread = try #require(UInt64(vector.gmThrId))
        var data = IMAPFetchData(sequence: 1)
        data.uid = 1
        data.gmMsgID = msg
        data.gmThreadID = thread
        let record = try #require(HeaderMapping.record(from: data, inAllMail: true))
        #expect(record.messageID == vector.messageId)
        #expect(record.threadID == vector.threadId)
        #expect(HeaderMapping.decimalID(ofHex: record.messageID) == msg)
    }

    @Test(arguments: try Vectors.ids.get().labels)
    func labelsMapToStoreIDs(_ vector: Vectors.LabelCase) {
        let result = LabelMapping.labelIDs(labels: vector.labels, flags: vector.flags)
        #expect(Set(result) == Set(vector.expect), "\(vector.name)")
    }

    @Test(arguments: try Vectors.structures.get().cases)
    func bodyStructureAttachments(_ vector: Vectors.StructureCase) throws {
        let line = "* 1 FETCH (UID 1 BODYSTRUCTURE \(vector.structure))\r\n"
        var cursor = IMAPCursor(bytes: Array(line.utf8), pos: 0)
        let response = try cursor.parseResponse()
        guard case let .fetch(data) = response else {
            Issue.record("not a FETCH response: \(vector.name)")
            return
        }
        #expect(data.hasAttachments == vector.hasAttachments, "\(vector.name)")
    }
}
