import Foundation
import GNCore
import GNImap
import GNStore

/// Label management. A Gmail label is an IMAP mailbox named by its full path ("Work/Reports"), which is also its id in the store.
/// These calls are online only (no queue): Gmail is asked first, and the local rows follow once it accepted, so the sidebar never
/// shows a label Gmail refused. Every call emits `labelsChanged` (and `threadsChanged` for the threads that carried the label).
/// A refusal is an `IMAPMailboxError` (duplicate, system label, bad name) that the UI can word.
extension AccountSync {
    /// Creates the user label `name` (its full name, "Parent/Child" for a nested one) and returns its id.
    @discardableResult
    public func createLabel(name: String) async throws -> String {
        try await server.createMailbox(name)
        try await store.addLabel(accountID: accountID, name: name)
        emit(.labelsChanged)
        return name
    }

    /// Renames the user label `id` to the full name `newName`. The labels nested under it follow ("Old/Child" becomes "New/Child"),
    /// as they do on Gmail; every row and message link is rewritten without a resync. Returns the renames applied locally.
    @discardableResult
    public func renameLabel(id: String, to newName: String) async throws -> [LabelRename] {
        let labels = try await store.labels(accountID: accountID)
        guard labels.contains(where: { $0.id == id && $0.kind == .user }) else { throw IMAPMailboxError.doesNotExist }
        try await server.renameMailbox(id, to: newName)
        let nested = labels.filter { $0.kind == .user && $0.id.hasPrefix(id + "/") }
        let renames = [LabelRename(from: id, to: newName)]
            + nested.map { LabelRename(from: $0.id, to: newName + $0.id.dropFirst(id.count)) }
        let threads = try await store.renameLabels(accountID: accountID, renames: renames)
        emit(.labelsChanged)
        if !threads.isEmpty { emit(.threadsChanged(threads)) }
        return renames
    }

    /// Deletes the user label `id` on Gmail and here. Messages keep existing; they only lose the label.
    public func deleteLabel(id: String) async throws {
        try await server.deleteMailbox(id)
        let threads = try await store.removeLabel(accountID: accountID, id: id)
        emit(.labelsChanged)
        if !threads.isEmpty { emit(.threadsChanged(threads)) }
    }
}
