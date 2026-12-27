import Foundation

/// Why creating, renaming or deleting a mailbox (a Gmail label) failed, in terms the UI can word.
public enum IMAPMailboxError: Error, Sendable, Equatable {
    /// A mailbox with that name exists (Gmail: `[ALREADYEXISTS]` or "Duplicate folder name").
    case alreadyExists
    /// The mailbox to rename or delete is not there.
    case doesNotExist
    /// A system mailbox (Inbox, Sent, `[Gmail]/...`) cannot be created, renamed or deleted.
    case reserved
    /// The server does not accept the name.
    case invalidName
    /// Anything else: the connection failed or the server refused for another reason.
    case imap(IMAPError)

    /// Sorts a refused command into one of the cases above. Gmail answers a tagged NO with a response code and a text; either may be
    /// missing, so both are looked at.
    init(refusal error: IMAPError) {
        guard case let .commandFailed(code, text) = error else {
            self = .imap(error)
            return
        }
        if case let .other(name, _)? = code {
            switch name.uppercased() {
            case "ALREADYEXISTS": self = .alreadyExists
            case "NONEXISTENT": self = .doesNotExist
            case "CANNOT", "NOPERM": self = .reserved
            default: self = Self.classify(text: text, fallback: error)
            }
        } else {
            self = Self.classify(text: text, fallback: error)
        }
    }

    private static func classify(text: String, fallback: IMAPError) -> Self {
        let lower = text.lowercased()
        if lower.contains("duplicate") || lower.contains("already exist") { return .alreadyExists }
        if lower.contains("does not exist") || lower.contains("nonexistent") || lower.contains("unknown") || lower.contains("no such") {
            return .doesNotExist
        }
        if lower.contains("system") || lower.contains("reserved") || lower.contains("cannot") || lower.contains("not allowed") { return .reserved }
        if lower.contains("invalid") || lower.contains("bad name") { return .invalidName }
        return .imap(fallback)
    }
}

extension IMAPConnection {
    /// CREATE `mailbox` (a Gmail label; "Parent/Child" nests). The name is sent as modified UTF-7.
    public func create(_ mailbox: String) async throws(IMAPMailboxError) {
        var command = IMAPCommandBuilder("CREATE")
        command.appendMailbox(mailbox)
        try await run(command)
    }

    /// RENAME `mailbox` to `newName`. Gmail renames the labels nested under it too.
    public func rename(_ mailbox: String, to newName: String) async throws(IMAPMailboxError) {
        var command = IMAPCommandBuilder("RENAME")
        command.appendMailbox(mailbox)
        command.appendMailbox(newName)
        try await run(command)
    }

    /// DELETE `mailbox` (removes the label from its messages; the messages stay in All Mail).
    public func delete(_ mailbox: String) async throws(IMAPMailboxError) {
        var command = IMAPCommandBuilder("DELETE")
        command.appendMailbox(mailbox)
        try await run(command)
    }

    private func run(_ command: IMAPCommandBuilder) async throws(IMAPMailboxError) {
        let result: IMAPCommandResult
        do {
            result = try await execute(command)
        } catch {
            throw .imap(error)
        }
        guard result.status == .ok else { throw IMAPMailboxError(refusal: .commandFailed(code: result.code, text: result.text)) }
    }
}
