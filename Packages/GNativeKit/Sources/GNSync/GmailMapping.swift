import Foundation
import GNCore
import GNImap
import GNMime
import GNStore

/// Gmail's IMAP view of labels and flags, in the ids the store keeps (system ids, user labels by name).
enum LabelMapping {
    /// The system label id of a Gmail IMAP label (`\\Inbox`), or the name itself for a user label. `nil` for backslash names we do not model.
    static func labelID(forGmailLabel label: String) -> String? {
        guard label.hasPrefix("\\") else { return label }
        switch label.lowercased() {
        case "\\inbox": return SystemLabel.inbox
        case "\\sent": return SystemLabel.sent
        case "\\draft", "\\drafts": return SystemLabel.draft
        case "\\starred", "\\flagged": return SystemLabel.starred
        case "\\important": return SystemLabel.important
        case "\\trash": return SystemLabel.trash
        case "\\spam", "\\junk": return SystemLabel.spam
        default: return nil
        }
    }

    /// The label as `X-GM-LABELS` writes it. `nil` for ids that are flags or not labels at all (UNREAD, STARRED, SENT, DRAFT, TRASH, SPAM).
    static func gmailLabel(forLabelID id: String) -> String? {
        switch id {
        case SystemLabel.inbox: "\\Inbox"
        case SystemLabel.important: "\\Important"
        case SystemLabel.unread, SystemLabel.starred, SystemLabel.sent, SystemLabel.draft, SystemLabel.trash, SystemLabel.spam: nil
        default: id
        }
    }

    /// Every label id of a message: its Gmail labels, `UNREAD` without `\\Seen`, `STARRED` with `\\Flagged`, `DRAFT` with `\\Draft`.
    static func labelIDs(labels: [String], flags: [String], extra: [String] = []) -> [String] {
        var ids = labels.compactMap(labelID(forGmailLabel:)) + extra
        let lower = Set(flags.map { $0.lowercased() })
        if !lower.contains("\\seen") { ids.append(SystemLabel.unread) }
        if lower.contains("\\flagged") { ids.append(SystemLabel.starred) }
        if lower.contains("\\draft") { ids.append(SystemLabel.draft) }
        var seen = Set<String>()
        return ids.filter { seen.insert($0).inserted }
    }

    /// The system labels the store shows for every account (Gmail's own list minus categories and chat).
    static let systemLabels: [(id: String, name: String)] = [
        (SystemLabel.inbox, "Inbox"), (SystemLabel.starred, "Starred"), (SystemLabel.sent, "Sent"), (SystemLabel.draft, "Drafts"),
        (SystemLabel.important, "Important"), (SystemLabel.spam, "Spam"), (SystemLabel.trash, "Trash"), (SystemLabel.unread, "Unread")
    ]
}

/// The special-use mailboxes of an account, found by their LIST attributes.
struct MailboxNames: Sendable, Equatable {
    var allMail = "[Gmail]/All Mail"
    var trash = "[Gmail]/Trash"
    var spam = "[Gmail]/Spam"
    var drafts = "[Gmail]/Drafts"
    var sent = "[Gmail]/Sent Mail"
    var inbox = "INBOX"

    init() {}

    init(_ entries: [IMAPListEntry]) {
        for entry in entries {
            if entry.has("\\All") { allMail = entry.name }
            if entry.has("\\Trash") { trash = entry.name }
            if entry.has("\\Junk") { spam = entry.name }
            if entry.has("\\Drafts") { drafts = entry.name }
            if entry.has("\\Sent") { sent = entry.name }
        }
    }

    /// The mailbox that holds a label's Trash or Spam messages.
    func bin(for label: String) -> String? {
        switch label {
        case SystemLabel.trash: trash
        case SystemLabel.spam: spam
        default: nil
        }
    }
}

/// IMAP fetch records into store records.
enum HeaderMapping {
    /// `nil` for a record that lacks what a message needs (ids, UID).
    static func record(from data: IMAPFetchData, inAllMail: Bool, binLabel: String? = nil) -> MessageHeaderRecord? {
        guard let uid = data.uid, let msgID = data.gmMsgIDHex, let threadID = data.gmThreadIDHex else { return nil }
        let content = (try? MessageReader.parseRaw(Array(data.headerFields ?? Data()))) ?? MessageContent()
        let headers = content.headers
        func address(_ mailbox: GNMime.Mailbox) -> EmailAddress { EmailAddress(name: mailbox.name, email: mailbox.address) }
        func bracketed(_ id: String) -> String { "<\(id)>" }
        return MessageHeaderRecord(
            allmailUID: inAllMail ? uid : nil,
            messageID: msgID,
            threadID: threadID,
            internalDate: data.internalDate ?? Date(timeIntervalSince1970: 0),
            sizeEstimate: data.size ?? 0,
            subject: headers.subject ?? "",
            from: headers.from.first.map(address),
            to: headers.to.map(address),
            cc: headers.cc.map(address),
            replyTo: headers.replyTo.map(address),
            dateHeader: headers.date.map { Date(timeIntervalSince1970: TimeInterval($0.unix)) },
            rfcMessageID: headers.messageID.map(bracketed),
            inReplyTo: headers.inReplyTo.first.map(bracketed),
            references: headers.references.map(bracketed),
            listID: headers.listID,
            snippet: "",
            labelIDs: LabelMapping.labelIDs(labels: data.labels ?? [], flags: data.flags ?? [], extra: binLabel.map { [$0] } ?? []),
            hasAttachments: data.hasAttachments ?? false
        )
    }

    /// The Gmail message id (hex) of a decimal `X-GM-MSGID`.
    static func decimalID(ofHex hex: String) -> UInt64? { UInt64(hex, radix: 16) }
}
