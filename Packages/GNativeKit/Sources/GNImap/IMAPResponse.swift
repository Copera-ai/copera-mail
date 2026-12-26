import Foundation

/// A parsed value of an IMAP response: atom, string (quoted or literal bytes), NIL or a parenthesized list.
public enum IMAPValue: Sendable, Equatable {
    case nilValue
    case atom(String)
    case string([UInt8])
    case list([IMAPValue])

    /// The text of an atom or string; nil for NIL and lists.
    public var text: String? {
        switch self {
        case let .atom(value): value
        case let .string(bytes): utf8String(bytes)
        case .nilValue, .list: nil
        }
    }

    public var items: [IMAPValue]? {
        if case let .list(values) = self { values } else { nil }
    }
}

public enum IMAPStatus: String, Sendable, Equatable {
    case ok = "OK"
    case no = "NO"
    case bad = "BAD"
    case bye = "BYE"
    case preauth = "PREAUTH"
}

/// A bracketed response code such as `[UIDVALIDITY 7]`.
public enum IMAPResponseCode: Sendable, Equatable {
    case uidValidity(UInt32)
    case uidNext(UInt32)
    case highestModSeq(UInt64)
    case noModSeq
    case capability([String])
    case permanentFlags([String])
    case readOnly
    case readWrite
    case authenticationFailed
    case authorizationFailed
    case alert
    case unavailable
    case closed
    /// `[APPENDUID validity uid]` (UIDPLUS) on a tagged OK for APPEND.
    case appendUID(validity: UInt32, uid: UInt32)
    /// `[COPYUID validity sources destinations]` (UIDPLUS) for COPY and MOVE.
    case copyUID(validity: UInt32, source: [UInt32], destination: [UInt32])
    case other(name: String, argument: String?)

    static func parse(_ raw: String) -> IMAPResponseCode {
        let trimmed = raw.trimmingCharacters(in: .whitespaces)
        let name: String
        let argument: String
        if let space = trimmed.firstIndex(of: " ") {
            name = String(trimmed[..<space]).uppercased()
            argument = String(trimmed[trimmed.index(after: space)...])
        } else {
            name = trimmed.uppercased()
            argument = ""
        }
        if let numeric = parseNumeric(name, argument) { return numeric }
        return parseFlagLike(name, argument)
    }

    private static func parseNumeric(_ name: String, _ argument: String) -> IMAPResponseCode? {
        switch name {
        case "UIDVALIDITY": if let value = UInt32(argument) { return .uidValidity(value) }
        case "UIDNEXT": if let value = UInt32(argument) { return .uidNext(value) }
        case "HIGHESTMODSEQ": if let value = UInt64(argument) { return .highestModSeq(value) }
        case "APPENDUID":
            let parts = argument.split(separator: " ")
            if parts.count == 2, let validity = UInt32(parts[0]), let uid = UInt32(parts[1]) { return .appendUID(validity: validity, uid: uid) }
        case "COPYUID":
            let parts = argument.split(separator: " ")
            if parts.count == 3, let validity = UInt32(parts[0]),
               let source = try? IMAPCursor.expandSet(String(parts[1])), let destination = try? IMAPCursor.expandSet(String(parts[2])) {
                return .copyUID(validity: validity, source: source, destination: destination)
            }
        default: break
        }
        return nil
    }

    private static func parseFlagLike(_ name: String, _ argument: String) -> IMAPResponseCode {
        switch name {
        case "NOMODSEQ": return .noModSeq
        case "CAPABILITY": return .capability(argument.split(separator: " ").map(String.init))
        case "PERMANENTFLAGS":
            let inner = argument.trimmingCharacters(in: CharacterSet(charactersIn: "()"))
            return .permanentFlags(inner.split(separator: " ").map(String.init))
        case "READ-ONLY": return .readOnly
        case "READ-WRITE": return .readWrite
        case "AUTHENTICATIONFAILED": return .authenticationFailed
        case "AUTHORIZATIONFAILED": return .authorizationFailed
        case "ALERT": return .alert
        case "UNAVAILABLE": return .unavailable
        case "CLOSED": return .closed
        default: break
        }
        return .other(name: name, argument: argument.isEmpty ? nil : argument)
    }
}

public struct IMAPListEntry: Sendable, Equatable {
    public var attributes: [String]
    public var delimiter: String?
    /// Decoded from modified UTF-7.
    public var name: String

    public func has(_ attribute: String) -> Bool {
        attributes.contains { $0.caseInsensitiveCompare(attribute) == .orderedSame }
    }
}

public struct IMAPESearch: Sendable, Equatable {
    public var tag: String?
    public var isUID: Bool
    public var count: Int?
    public var min: UInt32?
    public var max: UInt32?
    public var all: [UInt32]
}

/// One server response line (with any literals it carries).
public enum IMAPResponse: Sendable, Equatable {
    case continuation(String)
    case tagged(tag: String, status: IMAPStatus, code: IMAPResponseCode?, text: String)
    case status(IMAPStatus, code: IMAPResponseCode?, text: String)
    case exists(Int)
    case expunge(Int)
    case recent(Int)
    case fetch(IMAPFetchData)
    case list(IMAPListEntry)
    case search([UInt32])
    case esearch(IMAPESearch)
    case mailboxStatus(IMAPMailboxCounts)
    case capability([String])
    case flags([String])
    case other(keyword: String, values: [IMAPValue])
}

/// Unsolicited events surfaced while IDLE is running.
public enum IMAPEvent: Sendable, Equatable {
    case exists(Int)
    case expunge(Int)
    case recent(Int)
    case fetch(IMAPFetchData)

    init?(_ response: IMAPResponse) {
        switch response {
        case let .exists(count): self = .exists(count)
        case let .expunge(number): self = .expunge(number)
        case let .recent(count): self = .recent(count)
        case let .fetch(data): self = .fetch(data)
        default: return nil
        }
    }

    public var kindName: String {
        switch self {
        case .exists: "EXISTS"
        case .expunge: "EXPUNGE"
        case .recent: "RECENT"
        case .fetch: "FETCH"
        }
    }
}
