import Foundation
import GNImap
import GNSmtp

/// How urgent an IMAP operation is. The command connection runs one operation at a time; when it frees up, a waiting foreground
/// operation (the user opened a conversation, an attachment, Show Original) goes before every queued background one (backfill,
/// prefetch, sweeps). A running operation is never interrupted. Set it with `GatePriority.$current.withValue(.foreground)`; it flows
/// into the child tasks, so a deadline wrapper keeps it. The default is background.
public enum GatePriority: Sendable {
    case foreground
    case background

    @TaskLocal public static var current: GatePriority = .background
}

/// Runs one operation at a time on the command connection (SELECT plus the command must not interleave with another SELECT).
/// Two lanes, each FIFO: foreground waiters are served before background ones.
actor SerialGate {
    private var busy = false
    private var foregroundWaiters: [CheckedContinuation<Void, Never>] = []
    private var backgroundWaiters: [CheckedContinuation<Void, Never>] = []

    /// Operations queued behind the running one (tests).
    var waitingCount: (foreground: Int, background: Int) { (foregroundWaiters.count, backgroundWaiters.count) }

    func acquire(_ priority: GatePriority = GatePriority.current) async {
        if !busy {
            busy = true
            return
        }
        switch priority {
        case .foreground: await withCheckedContinuation { foregroundWaiters.append($0) }
        case .background: await withCheckedContinuation { backgroundWaiters.append($0) }
        }
    }

    func release() {
        if !foregroundWaiters.isEmpty {
            foregroundWaiters.removeFirst().resume()
        } else if !backgroundWaiters.isEmpty {
            backgroundWaiters.removeFirst().resume()
        } else {
            busy = false
        }
    }

    func run<T: Sendable>(_ body: @Sendable () async throws -> T) async throws -> T {
        await acquire()
        do {
            let value = try await body()
            release()
            return value
        } catch {
            release()
            throw error
        }
    }
}

/// `GmailServer` over an `IMAPConnectionPool`: the command connection serves everything except IDLE, which has its own.
public final class LiveGmailServer: GmailServer {
    static let headerItems = "UID FLAGS X-GM-MSGID X-GM-THRID X-GM-LABELS INTERNALDATE RFC822.SIZE "
        + "BODY.PEEK[HEADER.FIELDS (FROM TO CC REPLY-TO SUBJECT DATE MESSAGE-ID IN-REPLY-TO REFERENCES LIST-ID)] BODYSTRUCTURE"

    private let pool: IMAPConnectionPool
    private let gate = SerialGate()
    private let selection = Selection()

    /// The mailbox the command connection has selected (so a run of commands on one mailbox selects once).
    private actor Selection {
        var connection: ObjectIdentifier?
        var mailbox: String?

        func matches(_ id: ObjectIdentifier, _ name: String) -> Bool { connection == id && mailbox == name }
        func set(_ id: ObjectIdentifier?, _ name: String?) {
            connection = id
            mailbox = name
        }
    }

    public init(pool: IMAPConnectionPool) {
        self.pool = pool
    }

    private func command(_ mailbox: String?, forceSelect: Bool = false) async throws -> IMAPConnection {
        let connection = try await pool.connection(for: .command)
        if let mailbox {
            let id = ObjectIdentifier(connection)
            let already = await selection.matches(id, mailbox)
            if forceSelect || !already {
                await selection.set(nil, nil)
                _ = try await connection.select(mailbox)
                await selection.set(id, mailbox)
            }
        }
        return connection
    }

    public func listMailboxes() async throws -> [IMAPListEntry] {
        try await gate.run { try await self.command(nil).listMailboxes() }
    }

    public func createMailbox(_ mailbox: String) async throws {
        try await gate.run { try await self.command(nil).create(mailbox) }
    }

    public func renameMailbox(_ mailbox: String, to newName: String) async throws {
        try await gate.run { try await self.command(nil).rename(mailbox, to: newName) }
    }

    public func deleteMailbox(_ mailbox: String) async throws {
        try await gate.run { try await self.command(nil).delete(mailbox) }
    }

    public func select(_ mailbox: String) async throws -> IMAPMailboxStatus {
        try await gate.run {
            let connection = try await self.pool.connection(for: .command)
            await self.selection.set(nil, nil)
            let status = try await connection.select(mailbox)
            await self.selection.set(ObjectIdentifier(connection), mailbox)
            return status
        }
    }

    public func status(mailbox: String) async throws -> IMAPMailboxCounts {
        try await gate.run {
            // STATUS never changes the selected mailbox, so the cached selection stays valid.
            try await self.pool.connection(for: .command).status(mailbox, items: ["MESSAGES", "UNSEEN"])
        }
    }

    public func fetchHeaders(mailbox: String, uidSets: [String]) async throws -> [IMAPFetchData] {
        try await gate.run {
            let connection = try await self.command(mailbox)
            var records: [IMAPFetchData] = []
            for try await record in await connection.uidFetchStream(sets: uidSets, items: Self.headerItems) { records.append(record) }
            return records
        }
    }

    public func fetchHeaders(mailbox: String, sequenceSets: [String]) async throws -> [IMAPFetchData] {
        try await gate.run {
            let connection = try await self.command(mailbox)
            var records: [IMAPFetchData] = []
            for try await record in await connection.fetchStream(sequenceSets: sequenceSets, items: Self.headerItems) { records.append(record) }
            return records
        }
    }

    public func fetchChanges(mailbox: String, since modSeq: UInt64) async throws -> [IMAPFetchData] {
        try await gate.run {
            try await self.command(mailbox).uidFetch(set: "1:*", items: "UID FLAGS X-GM-LABELS", changedSince: modSeq)
        }
    }

    public func fetchIdentities(mailbox: String) async throws -> [IMAPFetchData] {
        try await gate.run {
            try await self.command(mailbox).uidFetch(set: "1:*", items: "UID FLAGS X-GM-MSGID X-GM-THRID")
        }
    }

    public func uids(mailbox: String) async throws -> [UInt32] {
        try await gate.run { try await self.command(mailbox).uidSearchAll().sorted() }
    }

    public func fetchMessages(mailbox: String, uids: [UInt32], prefix: Int?) async throws -> [UInt32: Data] {
        try await gate.run {
            let connection = try await self.command(mailbox)
            let item = prefix.map { "BODY.PEEK[]<0.\($0)>" } ?? "BODY.PEEK[]"
            var found: [UInt32: Data] = [:]
            for chunk in IMAPUIDSet.chunks(of: uids.sorted(), size: 8) {
                for record in try await connection.uidFetch(set: chunk, items: "UID " + item) {
                    if let uid = record.uid, let body = record.sections[""] { found[uid] = body }
                }
            }
            return found
        }
    }

    public func updateFlags(mailbox: String, uids: [UInt32], mode: IMAPStoreMode, flags: [String]) async throws {
        guard !uids.isEmpty else { return }
        try await gate.run {
            try await self.command(mailbox).uidStore(set: IMAPUIDSet.string(for: uids), mode: mode, flags: flags)
            return ()
        }
    }

    public func updateLabels(mailbox: String, uids: [UInt32], mode: IMAPStoreMode, labels: [String]) async throws {
        guard !uids.isEmpty else { return }
        try await gate.run {
            try await self.command(mailbox).uidStoreLabels(set: IMAPUIDSet.string(for: uids), mode: mode, labels: labels)
            return ()
        }
    }

    public func move(mailbox: String, uids: [UInt32], to destination: String) async throws -> IMAPMoveResult {
        try await gate.run {
            try await self.command(mailbox).uidMove(set: IMAPUIDSet.string(for: uids), to: destination)
        }
    }

    public func append(to mailbox: String, message: Data, flags: [String], date: Date?) async throws -> IMAPAppendResult {
        try await gate.run { try await self.command(nil).append(to: mailbox, message: message, flags: flags, date: date) }
    }

    public func deleteMessages(mailbox: String, uids: [UInt32]) async throws {
        guard !uids.isEmpty else { return }
        try await gate.run {
            let connection = try await self.command(mailbox)
            let set = IMAPUIDSet.string(for: uids)
            try await connection.uidStore(set: set, mode: .add, flags: ["\\Deleted"])
            try await connection.uidExpunge(set: set)
            return ()
        }
    }

    public func search(mailbox: String, gmRaw query: String) async throws -> [UInt32] {
        try await gate.run { try await self.command(mailbox).uidSearch(gmRaw: query).sorted() }
    }

    public func search(mailbox: String, criteria: String) async throws -> [UInt32] {
        try await gate.run { try await self.command(mailbox).uidSearch(criteria).sorted() }
    }

    public func idle(mailbox: String) async throws -> AsyncThrowingStream<IMAPEvent, any Error> {
        let connection = try await pool.connection(for: .idle)
        _ = try await connection.select(mailbox, readOnly: true)
        return await connection.idleEvents()
    }

    public func close() async {
        await pool.close()
        await selection.set(nil, nil)
    }
}

/// `MailSubmitting` over the SMTP client.
public struct LiveMailSubmitter: MailSubmitting {
    private let client: SMTPClient

    public init(client: SMTPClient) {
        self.client = client
    }

    public func send(sender: String, recipients: [String], data: Data) async throws {
        try await client.send(SMTPMessage(sender: sender, recipients: recipients, data: data))
    }
}
