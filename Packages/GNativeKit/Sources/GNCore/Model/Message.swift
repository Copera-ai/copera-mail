import Foundation

public struct Attachment: Hashable, Sendable, Codable {
    /// MIME part path inside the message, as GNMime addresses it (`""` root, `"0"`, `"1.0"`); unique per message.
    public var partID: String
    public var filename: String
    public var mimeType: String
    public var size: Int
    public var contentID: String?
    public var isInline: Bool

    public init(
        partID: String,
        filename: String = "",
        mimeType: String = "application/octet-stream",
        size: Int = 0,
        contentID: String? = nil,
        isInline: Bool = false
    ) {
        self.partID = partID
        self.filename = filename
        self.mimeType = mimeType
        self.size = size
        self.contentID = contentID
        self.isInline = isInline
    }
}

public struct Message: Hashable, Sendable, Codable, Identifiable {
    public var id: String
    public var accountID: AccountID
    public var threadID: String
    public var internalDate: Date
    public var sizeEstimate: Int
    public var snippet: String
    public var subject: String
    public var from: EmailAddress?
    public var to: [EmailAddress]
    public var cc: [EmailAddress]
    public var bcc: [EmailAddress]
    public var replyTo: [EmailAddress]
    public var dateHeader: Date?
    public var rfcMessageID: String?
    public var inReplyTo: String?
    public var references: [String]
    public var listID: String?
    public var labelIDs: [String]
    public var attachments: [Attachment]

    public var isUnread: Bool { labelIDs.contains(SystemLabel.unread) }

    public init(
        id: String,
        accountID: AccountID,
        threadID: String,
        internalDate: Date,
        sizeEstimate: Int = 0,
        snippet: String = "",
        subject: String = "",
        from: EmailAddress? = nil,
        to: [EmailAddress] = [],
        cc: [EmailAddress] = [],
        bcc: [EmailAddress] = [],
        replyTo: [EmailAddress] = [],
        dateHeader: Date? = nil,
        rfcMessageID: String? = nil,
        inReplyTo: String? = nil,
        references: [String] = [],
        listID: String? = nil,
        labelIDs: [String] = [],
        attachments: [Attachment] = []
    ) {
        self.id = id
        self.accountID = accountID
        self.threadID = threadID
        self.internalDate = internalDate
        self.sizeEstimate = sizeEstimate
        self.snippet = snippet
        self.subject = subject
        self.from = from
        self.to = to
        self.cc = cc
        self.bcc = bcc
        self.replyTo = replyTo
        self.dateHeader = dateHeader
        self.rfcMessageID = rfcMessageID
        self.inReplyTo = inReplyTo
        self.references = references
        self.listID = listID
        self.labelIDs = labelIDs
        self.attachments = attachments
    }
}

/// Which representation of a message body is cached.
public enum BodyFormat: String, Sendable, Codable {
    case full
    case raw
}
