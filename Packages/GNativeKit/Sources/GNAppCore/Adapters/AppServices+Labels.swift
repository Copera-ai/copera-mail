import Foundation
import GNCore
import GNImap
import GNSync

/// Why a label name cannot be used (the sheet shows the text next to the field).
public enum LabelNameError: Error, Equatable {
    case empty
    case tooLong
    case reserved
    case alreadyExists
    case invalidCharacters

    public var message: String {
        switch self {
        case .empty: "Enter a name for the label."
        case .tooLong: "Label names can have up to 225 characters."
        case .reserved: "That name is used by Gmail. Pick another."
        case .alreadyExists: "A label with this name already exists."
        case .invalidCharacters: "Label names can’t contain control characters or start or end with a slash."
        }
    }
}

public enum LabelNameRules {
    static let reservedNames: Set<String> = [
        "inbox", "sent", "draft", "drafts", "spam", "trash", "starred", "important", "unread", "chats", "all mail", "snoozed", "scheduled",
    ]

    /// The trimmed name, or the reason it is refused. `existing` are the full names of the account's labels; `ignoring` is the label being renamed.
    public static func validate(_ raw: String, existing: [String], ignoring: String? = nil) throws(LabelNameError) -> String {
        let name = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if name.isEmpty { throw .empty }
        if name.count > 225 { throw .tooLong }
        if name.unicodeScalars.contains(where: { $0.properties.generalCategory == .control }) || name.hasPrefix("/") || name.hasSuffix("/") {
            throw .invalidCharacters
        }
        if reservedNames.contains(name.lowercased()) { throw .reserved }
        let taken = existing.contains { $0.caseInsensitiveCompare(name) == .orderedSame && $0.caseInsensitiveCompare(ignoring ?? "\u{0}") != .orderedSame }
        if taken { throw .alreadyExists }
        return name
    }

    /// The renames a label's rename causes: the label itself and every label nested under it ("Old/Child" becomes "New/Child").
    /// `labels` are (id, full name) of the account's user labels. Throws when a new name is taken by a label that stays.
    public static func renamePlan(
        labels: [(id: String, name: String)], id: String, to newLeaf: String
    ) throws(LabelNameError) -> [(id: String, name: String)] {
        guard let current = labels.first(where: { $0.id == id }) else { return [] }
        let parent = current.name.lastIndex(of: "/").map { String(current.name[..<$0]) }
        let full = fullName(newLeaf, parent: parent)
        let moving = labels.filter { $0.id == id || $0.name.hasPrefix(current.name + "/") }
        let movingIDs = Set(moving.map(\.id))
        let renamed = moving.map { item in
            (id: item.id, name: item.id == id ? full : full + item.name.dropFirst(current.name.count))
        }
        let staying = labels.filter { !movingIDs.contains($0.id) }.map { $0.name.lowercased() }
        if renamed.contains(where: { staying.contains($0.name.lowercased()) }) { throw .alreadyExists }
        return renamed.map { (id: $0.id, name: String($0.name)) }
    }

    /// The full name of a label nested under `parent` ("Work" + "Reports" is "Work/Reports").
    public static func fullName(_ name: String, parent: String?) -> String {
        guard let parent, !parent.isEmpty else { return name }
        return "\(parent)/\(name)"
    }
}

extension AppServices {
    /// The full names of an account's user labels.
    public func userLabelNames(account: AccountID) async -> [String] {
        ((try? await store.labels(accountID: account)) ?? []).filter { $0.kind == .user }.map(\.name)
    }

    /// Creates a label on Gmail (IMAP CREATE) and in the sidebar, and returns its id (its full name, "Parent/Child" when nested).
    /// Online only: Gmail is asked first. Throws `LabelNameError` for a name that is refused before asking Gmail, and `IMAPMailboxError`
    /// (duplicate, system label) or an `IMAPError` when Gmail or the connection refuses; `labelErrorMessage(_:)` words all of them.
    @discardableResult
    public func createLabel(name: String, parent: String? = nil, account: AccountID) async throws -> String {
        guard let sync = await sync(for: account) else { throw AppServicesError.unknownAccount }
        let leaf = try LabelNameRules.validate(name, existing: [])
        let full = LabelNameRules.fullName(leaf, parent: parent)
        if await userLabelNames(account: account).contains(where: { $0.caseInsensitiveCompare(full) == .orderedSame }) { throw LabelNameError.alreadyExists }
        return try await sync.createLabel(name: full)
    }

    /// Renames a label (IMAP RENAME). `name` is the new last path component; the label stays under its parent, and the labels nested
    /// under it follow, on Gmail and here. Favourites move to the new names. Same errors as `createLabel`.
    public func renameLabel(id: String, to name: String, account: AccountID) async throws {
        guard let sync = await sync(for: account) else { throw AppServicesError.unknownAccount }
        let leaf = try LabelNameRules.validate(name, existing: [])
        let labels = ((try? await store.labels(accountID: account)) ?? []).filter { $0.kind == .user }.map { (id: $0.id, name: $0.name) }
        let plan = try LabelNameRules.renamePlan(labels: labels, id: id, to: leaf)
        guard let full = plan.first(where: { $0.id == id })?.name else { throw IMAPMailboxError.doesNotExist }
        guard full != id else { return }
        let renames = try await sync.renameLabel(id: id, to: full)
        for rename in renames where preferences.isFavorite(label: rename.from, account: account) {
            preferences.setFavorite(false, label: rename.from, account: account)
            preferences.setFavorite(true, label: rename.to, account: account)
        }
    }

    /// Deletes a label (IMAP DELETE). The messages stay; they only lose the label. Same errors as `createLabel`.
    public func deleteLabel(id: String, account: AccountID) async throws {
        guard let sync = await sync(for: account) else { throw AppServicesError.unknownAccount }
        try await sync.deleteLabel(id: id)
        preferences.setFavorite(false, label: id, account: account)
    }
}

/// The sentence the label sheets show for an error of `createLabel`, `renameLabel` or `deleteLabel`.
public func labelErrorMessage(_ error: any Error) -> String {
    switch error {
    case let name as LabelNameError: name.message
    case let mailbox as IMAPMailboxError:
        switch mailbox {
        case .alreadyExists: "A label with this name already exists."
        case .doesNotExist: "This label no longer exists on Gmail."
        case .reserved: "Gmail does not allow changing this label."
        case .invalidName: "Gmail does not accept this name. Try a different one."
        case let .imap(imap): labelErrorMessage(imap)
        }
    case let imap as IMAPError:
        switch imap {
        case .connection, .timeout: "Can’t reach Gmail. Check your connection and try again."
        case .authenticationFailed: "Gmail refused the sign-in. Update the app password in Settings."
        case .protocolViolation, .commandFailed: "Gmail could not do this. Try again in a moment."
        }
    case AppServicesError.unknownAccount: "This account is not available."
    default: "Something went wrong. Try again."
    }
}
