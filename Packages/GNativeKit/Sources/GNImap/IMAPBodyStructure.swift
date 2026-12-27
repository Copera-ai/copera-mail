import Foundation

/// Reads a `BODYSTRUCTURE` FETCH item (RFC 3501 section 7.4.2) far enough to tell whether a message carries attachments, so the
/// list can show the paperclip before any body is downloaded.
public enum IMAPBodyStructure {
    /// Parts that travel with a message but that no one calls an attachment (signatures).
    private static let ignoredSubtypes: Set<String> = ["pkcs7-signature", "x-pkcs7-signature", "pgp-signature"]

    /// Whether the message has a part a person would call an attachment:
    /// - any part with `Content-Disposition: attachment`;
    /// - a forwarded message (`message/rfc822`) that is not an inline part;
    /// - a named part that is not `text/*` nor multipart and is not `inline`.
    /// An inline image with a Content-ID inside `multipart/related` (a picture of the HTML body) does not count.
    public static func hasAttachments(_ structure: IMAPValue) -> Bool {
        hasAttachments(part: structure, parentIsRelated: false)
    }

    private static func hasAttachments(part: IMAPValue, parentIsRelated: Bool) -> Bool {
        guard let items = part.items, let first = items.first else { return false }
        if first.items != nil { return multipartHasAttachments(items) }
        return singlePartIsAttachment(items, parentIsRelated: parentIsRelated)
    }

    /// `(child child ... "subtype" [params disposition language location])`.
    private static func multipartHasAttachments(_ items: [IMAPValue]) -> Bool {
        let children = items.prefix { $0.items != nil }
        let subtype = items.dropFirst(children.count).first?.text?.lowercased() ?? ""
        let extensionData = Array(items.dropFirst(children.count + 1))
        if let disposition = extensionData.dropFirst().first, dispositionName(disposition) == "attachment" { return true }
        return children.contains { hasAttachments(part: $0, parentIsRelated: subtype == "related") }
    }

    /// `"type" "subtype" params id description encoding size ...`, then the type-specific fields, then
    /// `md5 disposition language location`.
    private static func singlePartIsAttachment(_ items: [IMAPValue], parentIsRelated: Bool) -> Bool {
        guard items.count >= 7, let type = items[0].text?.lowercased(), let subtype = items[1].text?.lowercased() else { return false }
        let parameters = parameterNames(items[2])
        let contentID = items[3].text
        // text/* has a line count after the size; message/rfc822 has an envelope, a body and a line count.
        var extensionIndex = 7
        if type == "text" { extensionIndex = 8 } else if type == "message", subtype == "rfc822" { extensionIndex = 10 }
        var disposition: String?
        var dispositionParameters: Set<String> = []
        if items.count > extensionIndex + 1 {
            disposition = dispositionName(items[extensionIndex + 1])
            dispositionParameters = items[extensionIndex + 1].items.flatMap { $0.count > 1 ? parameterNames($0[1]) : nil } ?? []
        }
        if disposition == "attachment" { return true }
        if ignoredSubtypes.contains(subtype) { return false }
        if parentIsRelated, contentID != nil, disposition != "attachment" { return false }
        if type == "message", subtype == "rfc822" { return disposition != "inline" }
        if type == "text" || type == "multipart" { return false }
        let named = !(parameters.union(dispositionParameters)).isDisjoint(with: ["name", "filename"])
        return named && disposition != "inline"
    }

    /// The lowercased disposition type of `("attachment" ("filename" "x"))`, `nil` for NIL.
    private static func dispositionName(_ value: IMAPValue) -> String? {
        value.items?.first?.text?.lowercased()
    }

    /// The lowercased names of a parameter list `("name" "x" "charset" "y")`; RFC 2231 forms (`filename*`, `filename*0`) count as `filename`.
    private static func parameterNames(_ value: IMAPValue) -> Set<String> {
        guard let items = value.items else { return [] }
        var names = Set<String>()
        var index = 0
        while index < items.count {
            if var name = items[index].text?.lowercased() {
                if let star = name.firstIndex(of: "*") { name = String(name[..<star]) }
                names.insert(name)
            }
            index += 2
        }
        return names
    }
}
