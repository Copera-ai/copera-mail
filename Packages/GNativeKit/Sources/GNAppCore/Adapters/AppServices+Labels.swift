import Foundation
import GNCore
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

    /// Creating, renaming and deleting labels need IMAP CREATE, RENAME and DELETE, which the client does not offer yet. A label is
    /// created on Gmail the first time it is applied to a message, so an existing label keeps working everywhere else.
    @discardableResult
    public func createLabel(name: String, parent: String? = nil, account: AccountID) async throws -> String {
        _ = LabelNameRules.fullName(try LabelNameRules.validate(name, existing: await userLabelNames(account: account)), parent: parent)
        throw AppServicesError.unsupported
    }

    public func renameLabel(id: String, to name: String, account: AccountID) async throws {
        throw AppServicesError.unsupported
    }

    public func deleteLabel(id: String, account: AccountID) async throws {
        throw AppServicesError.unsupported
    }
}
