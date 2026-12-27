import Foundation
import GNImap

/// What the sync engine needs from Gmail's IMAP side, one call per server round trip. The live implementation runs on the account's
/// `IMAPConnectionPool`; tests plug in an in-memory server. Every call names its mailbox, so callers never depend on which one is selected.
public protocol GmailServer: Sendable {
    /// LIST "" "*" (with SPECIAL-USE attributes).
    func listMailboxes() async throws -> [IMAPListEntry]
    /// CREATE: a new label ("Parent/Child" nests). Throws `IMAPMailboxError` when Gmail refuses (duplicate, system label, bad name).
    func createMailbox(_ mailbox: String) async throws
    /// RENAME: Gmail renames the labels nested under it too. Throws `IMAPMailboxError`.
    func renameMailbox(_ mailbox: String, to newName: String) async throws
    /// DELETE: removes the label from its messages (they stay in All Mail). Throws `IMAPMailboxError`.
    func deleteMailbox(_ mailbox: String) async throws
    /// SELECT, answering the mailbox's counters (EXISTS, UIDVALIDITY, UIDNEXT, HIGHESTMODSEQ).
    func select(_ mailbox: String) async throws -> IMAPMailboxStatus
    /// STATUS (MESSAGES UNSEEN): the exact size of a mailbox, without selecting it.
    func status(mailbox: String) async throws -> IMAPMailboxCounts
    /// Headers (UID, flags, Gmail ids and labels, date, size and the header fields a list row needs) of the messages in the UID sets.
    func fetchHeaders(mailbox: String, uidSets: [String]) async throws -> [IMAPFetchData]
    /// The same records for message sequence sets (`43501:44000`): "the newest N" without a SEARCH.
    func fetchHeaders(mailbox: String, sequenceSets: [String]) async throws -> [IMAPFetchData]
    /// UID, flags and labels of the messages changed since `modSeq` (CONDSTORE).
    func fetchChanges(mailbox: String, since modSeq: UInt64) async throws -> [IMAPFetchData]
    /// UID, Gmail ids and flags of every message (a Trash or Spam diff, and Drafts).
    func fetchIdentities(mailbox: String) async throws -> [IMAPFetchData]
    /// Every UID of the mailbox, ascending (ESEARCH).
    func uids(mailbox: String) async throws -> [UInt32]
    /// `BODY.PEEK[]` of each UID, or only its first `prefix` bytes. A message the server no longer has is missing from the answer.
    func fetchMessages(mailbox: String, uids: [UInt32], prefix: Int?) async throws -> [UInt32: Data]
    func updateFlags(mailbox: String, uids: [UInt32], mode: IMAPStoreMode, flags: [String]) async throws
    func updateLabels(mailbox: String, uids: [UInt32], mode: IMAPStoreMode, labels: [String]) async throws
    func move(mailbox: String, uids: [UInt32], to destination: String) async throws -> IMAPMoveResult
    func append(to mailbox: String, message: Data, flags: [String], date: Date?) async throws -> IMAPAppendResult
    /// Marks the messages `\\Deleted` and expunges exactly them.
    func deleteMessages(mailbox: String, uids: [UInt32]) async throws
    /// UID SEARCH X-GM-RAW.
    func search(mailbox: String, gmRaw query: String) async throws -> [UInt32]
    /// UID SEARCH with raw criteria (for example `X-GM-MSGID 123`).
    func search(mailbox: String, criteria: String) async throws -> [UInt32]
    /// IDLE on the mailbox: the stream yields EXISTS / EXPUNGE / FETCH events and ends with an error when the connection drops.
    func idle(mailbox: String) async throws -> AsyncThrowingStream<IMAPEvent, any Error>
    /// Closes the connections (the next call reconnects).
    func close() async
}

/// What the engine needs from the submission server.
public protocol MailSubmitting: Sendable {
    func send(sender: String, recipients: [String], data: Data) async throws
}
