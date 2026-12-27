import Foundation

/// The decoded items of one `* n FETCH (...)` response.
public struct IMAPFetchData: Sendable, Equatable {
    public var sequence: Int
    public var uid: UInt32?
    public var flags: [String]?
    public var modSeq: UInt64?
    public var gmMsgID: UInt64?
    public var gmThreadID: UInt64?
    /// Gmail labels: system names keep their backslash (`\\Inbox`), user labels are decoded from modified UTF-7.
    public var labels: [String]?
    public var internalDate: Date?
    public var size: Int?
    /// Body sections by upper-cased name, for example `HEADER.FIELDS (FROM TO)`; an empty key is the whole body (`BODY[]`).
    public var sections: [String: Data] = [:]
    /// The raw `BODYSTRUCTURE` item, when it was requested.
    public var bodyStructure: IMAPValue?

    public var gmThreadIDHex: String? { gmThreadID.map { String($0, radix: 16) } }
    public var gmMsgIDHex: String? { gmMsgID.map { String($0, radix: 16) } }

    /// Whether the message has attachments, from its `BODYSTRUCTURE` (`nil` when the item was not fetched).
    public var hasAttachments: Bool? { bodyStructure.map(IMAPBodyStructure.hasAttachments) }

    /// The bytes of the first `HEADER.FIELDS` section, if any.
    public var headerFields: Data? {
        sections.first { $0.key.hasPrefix("HEADER") }?.value
    }

    init(sequence: Int, items: [IMAPValue]) throws(IMAPParseFailure) {
        self.sequence = sequence
        guard items.count % 2 == 0 else { throw .invalid("FETCH items are not name/value pairs") }
        var index = 0
        while index < items.count {
            guard case let .atom(rawName) = items[index] else { throw .invalid("FETCH item name is not an atom") }
            let value = items[index + 1]
            index += 2
            let name = rawName.uppercased()
            switch name {
            case "UID": uid = number(value).flatMap { UInt32(exactly: $0) }
            case "FLAGS": flags = value.items?.compactMap(\.text) ?? []
            case "MODSEQ": modSeq = value.items?.first.flatMap(number)
            case "X-GM-MSGID": gmMsgID = number(value)
            case "X-GM-THRID": gmThreadID = number(value)
            case "X-GM-LABELS": labels = (value.items ?? []).compactMap(\.text).map(Self.decodeLabel)
            case "INTERNALDATE": internalDate = value.text.flatMap(IMAPDate.parse)
            case "RFC822.SIZE": size = number(value).flatMap { Int(exactly: $0) }
            default: applyBodyItem(name, value)
            }
        }
    }

    /// `BODYSTRUCTURE` and the `BODY[section]` items.
    private mutating func applyBodyItem(_ name: String, _ value: IMAPValue) {
        if name == "BODYSTRUCTURE" {
            bodyStructure = value
        } else if let section = Self.sectionName(name) {
            switch value {
            case let .string(bytes): sections[section] = Data(bytes)
            default: sections[section] = Data()
            }
        }
    }

    init(sequence: Int) {
        self.sequence = sequence
    }

    private func number(_ value: IMAPValue) -> UInt64? {
        value.text.flatMap { UInt64($0) }
    }

    private static func decodeLabel(_ label: String) -> String {
        label.hasPrefix("\\") ? label : ModifiedUTF7.decode(label)
    }

    /// `BODY[HEADER.FIELDS (A B)]<0>` becomes `HEADER.FIELDS (A B)`.
    private static func sectionName(_ name: String) -> String? {
        guard name.hasPrefix("BODY["), let close = name.lastIndex(of: "]") else { return nil }
        return String(name[name.index(name.startIndex, offsetBy: 5)..<close])
    }
}

/// INTERNALDATE: `17-Jul-1996 02:44:25 -0700`.
enum IMAPDate {
    private static let months = ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC"]
    private static let calendar: Calendar = {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(secondsFromGMT: 0)!
        return calendar
    }()

    /// APPEND date-time in UTC: `26-Dec-2026 10:00:00 +0000`.
    static func format(_ date: Date) -> String {
        let parts = calendar.dateComponents([.year, .month, .day, .hour, .minute, .second], from: date)
        return String(
            format: "%02d-%@-%04d %02d:%02d:%02d +0000",
            parts.day ?? 1, months[(parts.month ?? 1) - 1].capitalized, parts.year ?? 1970, parts.hour ?? 0, parts.minute ?? 0, parts.second ?? 0
        )
    }

    static func parse(_ text: String) -> Date? {
        let parts = text.split(separator: " ", omittingEmptySubsequences: true)
        guard parts.count == 3 else { return nil }
        let date = parts[0].split(separator: "-")
        let time = parts[1].split(separator: ":")
        guard date.count == 3, time.count == 3,
              let day = Int(date[0]), let year = Int(date[2]),
              let month = months.firstIndex(of: date[1].uppercased()),
              let hour = Int(time[0]), let minute = Int(time[1]), let second = Int(time[2]),
              let offset = offsetSeconds(String(parts[2]))
        else { return nil }
        let components = DateComponents(year: year, month: month + 1, day: day, hour: hour, minute: minute, second: second)
        return calendar.date(from: components).map { $0.addingTimeInterval(TimeInterval(-offset)) }
    }

    private static func offsetSeconds(_ text: String) -> Int? {
        guard text.count == 5, let sign = text.first, sign == "+" || sign == "-",
              let hours = Int(text.dropFirst().prefix(2)), let minutes = Int(text.suffix(2)) else { return nil }
        let seconds = hours * 3600 + minutes * 60
        return sign == "-" ? -seconds : seconds
    }
}
