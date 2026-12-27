import Foundation
import GNCore
import GRDB

public enum GNStoreModule {
    public static let name = "GNStore"
}

/// Builds statement arguments from a heterogeneous list (the plain array initialiser is failable and untyped).
func makeArguments(_ values: [(any DatabaseValueConvertible)?]) -> StatementArguments {
    StatementArguments(AnySequence(values))
}

/// Typed errors of the store.
public enum StoreError: Error, Equatable {
    case accountNotFound(AccountID)
    case notFound(String)
    case invalidState(String)
    case blobIO(String)
}

/// The local mail database: accounts, mail, search, journal, outbox and the rest, over GRDB.
///
/// Every method is `async`: the work runs on GRDB's reader/writer queues, never on the caller.
/// `MailStore` is `Sendable`: GRDB serialises access, there is no other mutable state.
public final class MailStore: Sendable {
    let writer: any DatabaseWriter
    let blobDirectory: URL
    /// True when the store created `blobDirectory` itself as a throwaway folder (tests): removed on deinit.
    private let removesBlobDirectoryOnDeinit: Bool

    init(writer: any DatabaseWriter, blobDirectory: URL, removesBlobDirectoryOnDeinit: Bool = false) throws {
        self.writer = writer
        self.blobDirectory = blobDirectory
        self.removesBlobDirectoryOnDeinit = removesBlobDirectoryOnDeinit
        try FileManager.default.createDirectory(at: blobDirectory, withIntermediateDirectories: true)
        try Schema.makeMigrator().migrate(writer)
    }

    deinit {
        if removesBlobDirectoryOnDeinit { try? FileManager.default.removeItem(at: blobDirectory) }
    }

    /// Default location: `~/Library/Application Support/Copera Mail/mail.sqlite`.
    public static var defaultDatabaseURL: URL {
        URL.applicationSupportDirectory.appending(path: "Copera Mail", directoryHint: .isDirectory)
            .appending(path: "mail.sqlite", directoryHint: .notDirectory)
    }

    /// Opens (creating if needed) a WAL `DatabasePool` at `url`. Blobs live in a `blobs` folder beside it
    /// unless `blobDirectory` says otherwise.
    public static func open(at url: URL = defaultDatabaseURL, blobDirectory: URL? = nil) throws -> MailStore {
        let directory = url.deletingLastPathComponent()
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        var configuration = Configuration()
        configuration.foreignKeysEnabled = true
        let blobs = blobDirectory ?? directory.appending(path: "blobs", directoryHint: .isDirectory)
        try discardOutdatedDatabase(at: url, blobDirectory: blobs)
        let pool = try DatabasePool(path: url.path(percentEncoded: false), configuration: configuration)
        return try MailStore(writer: pool, blobDirectory: blobs)
    }

    /// Big-bang reset: a database file made by an older build (its `user_version` is not `Schema.version`) is deleted with its
    /// WAL files and blob cache; `open` then creates the current schema. There is no migration code.
    private static func discardOutdatedDatabase(at url: URL, blobDirectory: URL) throws {
        let manager = FileManager.default
        let path = url.path(percentEncoded: false)
        guard manager.fileExists(atPath: path) else { return }
        let version: Int32 = try DatabaseQueue(path: path).read { db in try Int32.fetchOne(db, sql: "PRAGMA user_version") ?? 0 }
        guard version != Schema.version else { return }
        for suffix in ["", "-wal", "-shm", "-journal"] where manager.fileExists(atPath: path + suffix) {
            try manager.removeItem(atPath: path + suffix)
        }
        if manager.fileExists(atPath: blobDirectory.path(percentEncoded: false)) { try manager.removeItem(at: blobDirectory) }
    }

    /// An in-memory database (a `DatabaseQueue`) for tests; blobs go to `blobDirectory` or a fresh temp folder.
    public static func inMemory(blobDirectory: URL? = nil) throws -> MailStore {
        let directory = blobDirectory ?? FileManager.default.temporaryDirectory
            .appending(path: "copera-mail-blobs-\(UUID().uuidString)", directoryHint: .isDirectory)
        return try MailStore(writer: DatabaseQueue(), blobDirectory: directory, removesBlobDirectoryOnDeinit: blobDirectory == nil)
    }

    /// A temporary on-disk WAL database (for tests that need a real pool). Returns the store and its root folder.
    public static func temporary() throws -> (store: MailStore, root: URL) {
        let root = FileManager.default.temporaryDirectory.appending(path: "copera-mail-store-\(UUID().uuidString)", directoryHint: .isDirectory)
        let store = try open(at: root.appending(path: "mail.sqlite", directoryHint: .notDirectory))
        return (store, root)
    }

    // MARK: Helpers

    static func ms(_ date: Date) -> Int64 {
        Int64((date.timeIntervalSince1970 * 1000).rounded())
    }

    static func date(_ ms: Int64) -> Date {
        Date(timeIntervalSince1970: Double(ms) / 1000)
    }

    /// Empty lists (most `cc`, `reply_to` and `references` columns) skip the encoder.
    static func encode<Element: Encodable>(_ value: [Element]) -> String {
        value.isEmpty ? "[]" : encodeJSON(value)
    }

    static func encode<T: Encodable>(_ value: T) -> String {
        encodeJSON(value)
    }

    private static func encodeJSON<T: Encodable>(_ value: T) -> String {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys]
        guard let data = try? encoder.encode(value) else { return "[]" }
        return String(bytes: data, encoding: .utf8) ?? "[]"
    }

    static func decode<T: Decodable>(_ type: T.Type, from json: String?, default fallback: T) -> T {
        guard let json, let data = json.data(using: .utf8), let value = try? JSONDecoder().decode(type, from: data) else { return fallback }
        return value
    }
}
