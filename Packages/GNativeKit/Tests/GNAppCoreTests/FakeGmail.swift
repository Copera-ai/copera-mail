import Foundation
import GNCore
@testable import GNImap
@testable import GNSync
import Synchronization

/// An in-memory Gmail IMAP server: All Mail holds every message except Trash and Spam, labels and flags live on the message, UIDs and
/// modseqs only grow. Every fixture is fictitious.
final class FakeGmail: GmailServer, MailSubmitting {
    struct Message {
        var gmID: UInt64
        var thread: UInt64
        var raw: Data
        var flags: Set<String>
        var labels: Set<String>
        var date: Date
        var box: String
        var uid: UInt32
        var modSeq: UInt64
        /// The `BODYSTRUCTURE` the server reports with a header fetch (`nil`: the message has no attachments).
        var structure: IMAPValue?
    }

    struct State {
        var messages: [Message] = []
        var nextUID: [String: UInt32] = [:]
        var uidValidity: [String: UInt32] = [:]
        var modSeq: UInt64 = 1
        var nextID: UInt64 = 0x1000
        var calls: [String] = []
        var sent: [(sender: String, recipients: [String], data: Data)] = []
        var failure: (any Error)?
        var idleContinuations: [AsyncThrowingStream<IMAPEvent, any Error>.Continuation] = []
        var emptyUIDs = false
        /// The user labels (mailboxes) of the account.
        var userLabels: [String] = ["Receipts"]
    }

    static let inbox = "INBOX"
    static let allMail = "[Gmail]/All Mail"
    static let trash = "[Gmail]/Trash"
    static let spam = "[Gmail]/Spam"
    static let drafts = "[Gmail]/Drafts"
    static let sent = "[Gmail]/Sent Mail"

    let email: String
    let state = Mutex(State())

    init(email: String = "alice@example.test") { self.email = email }

    // MARK: Seeding

    /// Adds a message and returns its hex Gmail id (the store's message id).
    @discardableResult
    func addMessage(
        thread: String, id: String? = nil, ageSeconds: Int64 = 0, labels: Set<String> = ["\\Inbox"], flags: Set<String> = [],
        subject: String = "Hello", from: String = "bob@example.test", body: String = "Plain text body.", box: String = allMail,
        rawOverride: Data? = nil
    ) -> String {
        state.withLock { state in
            state.nextID += 1
            let gmID = state.nextID
            let threadID = UInt64(thread, radix: 16) ?? 0x9000
            let raw = rawOverride ?? Self.raw(id: id ?? "m\(gmID)", from: from, to: email, subject: subject, body: body)
            let date = Date(timeIntervalSince1970: 1_700_000_000 - Double(ageSeconds))
            Self.insert(&state, Message(gmID: gmID, thread: threadID, raw: raw, flags: flags, labels: labels, date: date, box: box, uid: 0, modSeq: 0))
            return String(gmID, radix: 16)
        }
    }

    static func raw(id: String, from: String, to: String, subject: String, body: String) -> Data {
        let text = "From: Bob <\(from)>\r\nTo: \(to)\r\nSubject: \(subject)\r\nDate: Tue, 14 Nov 2023 22:13:20 +0000\r\n"
            + "Message-ID: <\(id)@example.test>\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n\(body)\r\n"
        return Data(text.utf8)
    }

    private static func insert(_ state: inout State, _ message: Message) {
        var message = message
        let uid = state.nextUID[message.box, default: 1]
        state.nextUID[message.box] = uid + 1
        state.modSeq += 1
        message.uid = uid
        message.modSeq = state.modSeq
        state.messages.append(message)
    }

    func mutate(hex: String, _ change: (inout Message) -> Void) {
        state.withLock { state in
            guard let index = state.messages.firstIndex(where: { String($0.gmID, radix: 16) == hex }) else { return }
            change(&state.messages[index])
            state.modSeq += 1
            state.messages[index].modSeq = state.modSeq
        }
    }

    /// Removes a message from the server (expunged elsewhere).
    func expunge(hex: String) {
        state.withLock { state in state.messages.removeAll { String($0.gmID, radix: 16) == hex } }
    }

    func bumpUIDValidity(_ mailbox: String = FakeGmail.allMail) {
        state.withLock { $0.uidValidity[mailbox, default: 1] += 1 }
    }

    func setFailure(_ error: (any Error)?) { state.withLock { $0.failure = error } }
    var calls: [String] { state.withLock { $0.calls } }
    var sentMessages: [(sender: String, recipients: [String], data: Data)] { state.withLock { $0.sent } }
    func message(_ hex: String) -> Message? { state.withLock { $0.messages.first { String($0.gmID, radix: 16) == hex } } }
    func count(in mailbox: String) -> Int { state.withLock { Self.members($0, mailbox).count } }

    /// Wakes every open IDLE the way a server does when mail arrives.
    func pushIdle(_ event: IMAPEvent = .exists(1)) {
        state.withLock { $0.idleContinuations.forEach { $0.yield(event) } }
    }

    private static func members(_ state: State, _ mailbox: String) -> [Message] {
        let all = state.messages
        switch mailbox {
        case inbox: return all.filter { $0.box == allMail && $0.labels.contains("\\Inbox") }
        case allMail: return all.filter { $0.box == allMail }
        default: return all.filter { $0.box == mailbox }
        }
    }

    /// The UID a message has in the mailbox (Inbox UIDs are All Mail UIDs here: the engine only uses All Mail for the Inbox).
    /// What a plain text message reports as its `BODYSTRUCTURE`.
    static let plainStructure: IMAPValue = .list([
        .string(Array("TEXT".utf8)), .string(Array("PLAIN".utf8)), .nilValue, .nilValue, .nilValue, .string(Array("7BIT".utf8)),
        .atom("10"), .atom("1"), .nilValue, .nilValue, .nilValue, .nilValue,
    ])

    private func record(_ message: Message, items: Set<String>) -> IMAPFetchData {
        var data = IMAPFetchData(sequence: 0)
        data.uid = message.uid
        data.flags = Array(message.flags).sorted()
        data.modSeq = message.modSeq
        data.gmMsgID = message.gmID
        data.gmThreadID = message.thread
        data.labels = Array(message.labels).sorted()
        data.internalDate = message.date
        data.size = message.raw.count
        if items.contains("headers") {
            let split = message.raw.range(of: Data("\r\n\r\n".utf8)).map { message.raw[..<$0.upperBound] } ?? message.raw[...]
            data.sections["HEADER.FIELDS (FROM TO CC REPLY-TO SUBJECT DATE MESSAGE-ID IN-REPLY-TO REFERENCES LIST-ID)"] = Data(split)
            data.bodyStructure = message.structure ?? Self.plainStructure
        }
        return data
    }

    private func record(_ calls: String) throws {
        try state.withLock { state in
            state.calls.append(calls)
            if let failure = state.failure { throw failure }
        }
    }

    // MARK: GmailServer

    func listMailboxes() async throws -> [IMAPListEntry] {
        try record("list")
        return [
            IMAPListEntry(attributes: [], delimiter: "/", name: "INBOX"),
            IMAPListEntry(attributes: ["\\All"], delimiter: "/", name: Self.allMail),
            IMAPListEntry(attributes: ["\\Trash"], delimiter: "/", name: Self.trash),
            IMAPListEntry(attributes: ["\\Junk"], delimiter: "/", name: Self.spam),
            IMAPListEntry(attributes: ["\\Drafts"], delimiter: "/", name: Self.drafts),
            IMAPListEntry(attributes: ["\\Sent"], delimiter: "/", name: Self.sent),
            IMAPListEntry(attributes: ["\\Noselect"], delimiter: "/", name: "[Gmail]")
        ] + state.withLock { $0.userLabels }.map { IMAPListEntry(attributes: [], delimiter: "/", name: $0) }
    }

    func createMailbox(_ mailbox: String) async throws {
        try record("create \(mailbox)")
        try state.withLock { state in
            if Self.isSystemName(mailbox) { throw IMAPMailboxError.reserved }
            if state.userLabels.contains(where: { $0.caseInsensitiveCompare(mailbox) == .orderedSame }) { throw IMAPMailboxError.alreadyExists }
            state.userLabels.append(mailbox)
        }
    }

    func renameMailbox(_ mailbox: String, to newName: String) async throws {
        try record("rename \(mailbox) \(newName)")
        try state.withLock { state in
            guard state.userLabels.contains(mailbox) else { throw IMAPMailboxError.doesNotExist }
            if Self.isSystemName(newName) { throw IMAPMailboxError.reserved }
            if state.userLabels.contains(where: { $0.caseInsensitiveCompare(newName) == .orderedSame && $0 != mailbox }) {
                throw IMAPMailboxError.alreadyExists
            }
            func moved(_ name: String) -> String? {
                if name == mailbox { return newName }
                return name.hasPrefix(mailbox + "/") ? newName + name.dropFirst(mailbox.count) : nil
            }
            state.userLabels = state.userLabels.map { moved($0) ?? $0 }
            for index in state.messages.indices {
                state.messages[index].labels = Set(state.messages[index].labels.map { moved($0) ?? $0 })
            }
        }
    }

    func deleteMailbox(_ mailbox: String) async throws {
        try record("delete \(mailbox)")
        try state.withLock { state in
            if Self.isSystemName(mailbox) { throw IMAPMailboxError.reserved }
            guard state.userLabels.contains(mailbox) else { throw IMAPMailboxError.doesNotExist }
            state.userLabels.removeAll { $0 == mailbox }
            for index in state.messages.indices { state.messages[index].labels.remove(mailbox) }
        }
    }

    private static func isSystemName(_ name: String) -> Bool {
        name == inbox || name.hasPrefix("[Gmail]")
    }

    func status(mailbox: String) async throws -> IMAPMailboxCounts {
        // Not recorded in `calls`: it runs every cycle and tests assert on the calls the cycle itself makes.
        state.withLock { state in
            let members = Self.members(state, mailbox)
            var counts = IMAPMailboxCounts(name: mailbox)
            counts.messages = members.count
            counts.unseen = members.filter { !$0.flags.contains("\\Seen") }.count
            return counts
        }
    }

    func select(_ mailbox: String) async throws -> IMAPMailboxStatus {
        try record("select \(mailbox)")
        return state.withLock { state in
            var status = IMAPMailboxStatus(readOnly: false)
            status.exists = Self.members(state, mailbox).count
            status.uidNext = state.nextUID[mailbox, default: 1]
            status.uidValidity = state.uidValidity[mailbox, default: 1]
            status.highestModSeq = state.modSeq
            return status
        }
    }

    func fetchHeaders(mailbox: String, uidSets: [String]) async throws -> [IMAPFetchData] {
        try record("headers \(mailbox) \(uidSets.joined(separator: " "))")
        return state.withLock { state in
            Self.members(state, mailbox).filter { message in uidSets.contains { Self.contains($0, message.uid, state.nextUID[mailbox, default: 1]) } }
                .map { record($0, items: ["headers"]) }
        }
    }

    func fetchHeaders(mailbox: String, sequenceSets: [String]) async throws -> [IMAPFetchData] { [] }

    func fetchChanges(mailbox: String, since modSeq: UInt64) async throws -> [IMAPFetchData] {
        try record("changes \(mailbox)")
        return state.withLock { state in Self.members(state, mailbox).filter { $0.modSeq > modSeq }.map { record($0, items: []) } }
    }

    func fetchIdentities(mailbox: String) async throws -> [IMAPFetchData] {
        try record("identities \(mailbox)")
        return state.withLock { state in Self.members(state, mailbox).map { record($0, items: []) } }
    }

    func uids(mailbox: String) async throws -> [UInt32] {
        try record("uids \(mailbox)")
        return state.withLock { state in state.emptyUIDs ? [] : Self.members(state, mailbox).map(\.uid).sorted() }
    }

    func fetchMessages(mailbox: String, uids: [UInt32], prefix: Int?) async throws -> [UInt32: Data] {
        try record("bodies \(mailbox) \(uids.count)")
        return state.withLock { state in
            var out: [UInt32: Data] = [:]
            for message in Self.members(state, mailbox) where uids.contains(message.uid) {
                out[message.uid] = prefix.map { Data(message.raw.prefix($0)) } ?? message.raw
            }
            return out
        }
    }

    func updateFlags(mailbox: String, uids: [UInt32], mode: IMAPStoreMode, flags: [String]) async throws {
        try record("flags \(mailbox) \(mode) \(flags.joined(separator: ","))")
        change(mailbox, uids) { message in
            switch mode {
            case .add: message.flags.formUnion(flags)
            case .remove: message.flags.subtract(flags)
            case .replace: message.flags = Set(flags)
            }
        }
    }

    func updateLabels(mailbox: String, uids: [UInt32], mode: IMAPStoreMode, labels: [String]) async throws {
        try record("labels \(mailbox) \(mode) \(labels.joined(separator: ","))")
        change(mailbox, uids) { message in
            switch mode {
            case .add: message.labels.formUnion(labels)
            case .remove: message.labels.subtract(labels)
            case .replace: message.labels = Set(labels)
            }
        }
    }

    private func change(_ mailbox: String, _ uids: [UInt32], _ body: (inout Message) -> Void) {
        state.withLock { state in
            for index in state.messages.indices {
                let message = state.messages[index]
                guard Self.members(state, mailbox).contains(where: { $0.gmID == message.gmID }), uids.contains(message.uid) else { continue }
                body(&state.messages[index])
                state.modSeq += 1
                state.messages[index].modSeq = state.modSeq
            }
        }
    }

    func move(mailbox: String, uids: [UInt32], to destination: String) async throws -> IMAPMoveResult {
        try record("move \(mailbox) -> \(destination)")
        return state.withLock { state in
            var destinationUIDs: [UInt32] = []
            for index in state.messages.indices {
                let message = state.messages[index]
                guard Self.members(state, mailbox).contains(where: { $0.gmID == message.gmID }), uids.contains(message.uid) else { continue }
                let target = destination == Self.inbox ? Self.allMail : destination
                let uid = state.nextUID[target, default: 1]
                state.nextUID[target] = uid + 1
                state.modSeq += 1
                state.messages[index].box = target
                state.messages[index].uid = uid
                state.messages[index].modSeq = state.modSeq
                if destination == Self.inbox { state.messages[index].labels.insert("\\Inbox") }
                if target == Self.trash || target == Self.spam { state.messages[index].labels.remove("\\Inbox") }
                destinationUIDs.append(uid)
            }
            return IMAPMoveResult(uidValidity: 1, sourceUIDs: uids, destinationUIDs: destinationUIDs)
        }
    }

    func append(to mailbox: String, message: Data, flags: [String], date: Date?) async throws -> IMAPAppendResult {
        try record("append \(mailbox)")
        return state.withLock { state in
            state.nextID += 1
            let uid = state.nextUID[mailbox, default: 1]
            Self.insert(&state, Message(
                gmID: state.nextID, thread: state.nextID, raw: message, flags: Set(flags), labels: [], date: date ?? Date(), box: mailbox, uid: 0, modSeq: 0
            ))
            return IMAPAppendResult(uidValidity: 1, uid: uid)
        }
    }

    func deleteMessages(mailbox: String, uids: [UInt32]) async throws {
        try record("delete \(mailbox) \(uids.count)")
        state.withLock { state in
            let doomed = Set(Self.members(state, mailbox).filter { uids.contains($0.uid) }.map(\.gmID))
            state.messages.removeAll { doomed.contains($0.gmID) }
        }
    }

    func search(mailbox: String, gmRaw query: String) async throws -> [UInt32] {
        try record("search \(mailbox) \(query)")
        return state.withLock { state in
            Self.members(state, mailbox).filter { message in
                let text = String(bytes: message.raw, encoding: .utf8) ?? ""
                if query.isEmpty { return true }
                if query == "in:inbox" { return message.labels.contains("\\Inbox") }
                if query == "is:unread" { return !message.flags.contains("\\Seen") }
                if query.hasPrefix("label:") { return message.labels.contains(String(query.dropFirst(6)).replacingOccurrences(of: "\"", with: "")) }
                if query.hasPrefix("rfc822msgid:") { return text.contains("Message-ID: <\(query.dropFirst(12))>") }
                return text.localizedCaseInsensitiveContains(query)
            }.map(\.uid).sorted()
        }
    }

    func search(mailbox: String, criteria: String) async throws -> [UInt32] {
        try record("search-criteria \(mailbox)")
        guard criteria.hasPrefix("X-GM-MSGID "), let id = UInt64(criteria.dropFirst(11)) else { return [] }
        return state.withLock { state in Self.members(state, mailbox).filter { $0.gmID == id }.map(\.uid) }
    }

    func idle(mailbox: String) async throws -> AsyncThrowingStream<IMAPEvent, any Error> {
        try record("idle \(mailbox)")
        let (stream, continuation) = AsyncThrowingStream<IMAPEvent, any Error>.makeStream()
        state.withLock { $0.idleContinuations.append(continuation) }
        return stream
    }

    func close() async {
        state.withLock { state in
            state.idleContinuations.forEach { $0.finish() }
            state.idleContinuations = []
        }
    }

    // MARK: MailSubmitting

    func send(sender: String, recipients: [String], data: Data) async throws {
        try record("smtp")
        state.withLock { state in
            state.sent.append((sender, recipients, data))
            // Gmail files the copy in Sent and All Mail by itself.
            state.nextID += 1
            Self.insert(&state, Message(
                gmID: state.nextID, thread: state.nextID, raw: data, flags: ["\\Seen"], labels: ["\\Sent"], date: Date(), box: Self.allMail, uid: 0, modSeq: 0
            ))
        }
    }

    private static func contains(_ set: String, _ uid: UInt32, _ next: UInt32) -> Bool {
        set.split(separator: ",").contains { part in
            let bounds = part.split(separator: ":", omittingEmptySubsequences: false).map(String.init)
            func value(_ text: String) -> UInt32 { text == "*" ? next : UInt32(text) ?? 0 }
            if bounds.count == 1 { return value(bounds[0]) == uid }
            let low = min(value(bounds[0]), value(bounds[1]))
            let high = max(value(bounds[0]), value(bounds[1]))
            return uid >= low && uid <= high
        }
    }
}
