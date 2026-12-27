import Foundation

/// What an account's Settings page shows about its mailbox: the server's totals, the header download and the last sync.
/// Plain numbers only; `AccountMailboxText` turns them into the page's words.
public struct AccountMailboxSummary: Sendable, Equatable {
    /// "N of M" of a download in flight.
    public struct Download: Sendable, Equatable {
        public var done: Int
        public var total: Int

        public init(done: Int, total: Int) {
            self.done = done
            self.total = total
        }
    }

    /// Messages in All Mail as the server last said (IMAP STATUS); `nil` before the first answer.
    public var allMailMessages: Int?
    public var inboxMessages: Int?
    public var inboxUnread: Int?
    /// Message headers kept in the local store.
    public var downloadedMessages: Int
    public var download: Download?
    public var lastSync: Date?
    /// Cached message bodies and attachments on this Mac; `nil` when not measured.
    public var storageBytes: Int64?

    public init(
        allMailMessages: Int? = nil, inboxMessages: Int? = nil, inboxUnread: Int? = nil, downloadedMessages: Int = 0,
        download: Download? = nil, lastSync: Date? = nil, storageBytes: Int64? = nil
    ) {
        self.allMailMessages = allMailMessages
        self.inboxMessages = inboxMessages
        self.inboxUnread = inboxUnread
        self.downloadedMessages = downloadedMessages
        self.download = download
        self.lastSync = lastSync
        self.storageBytes = storageBytes
    }
}

/// The words of the Mailbox section: full numbers with the locale's grouping (no "k" compaction), "—" while unknown.
public struct AccountMailboxText: Sendable, Equatable {
    public static let unknown = "—"

    public var messages: String
    public var inbox: String
    public var downloaded: String
    public var lastSynced: String
    public var storage: String?

    public init(_ summary: AccountMailboxSummary, now: Date = Date(), locale: Locale = .current) {
        func grouped(_ value: Int) -> String { groupedCount(value, locale: locale) }
        if let total = summary.allMailMessages {
            messages = total == 1 ? "1 message" : "\(grouped(total)) messages"
        } else {
            messages = Self.unknown
        }
        if let unread = summary.inboxUnread, let total = summary.inboxMessages {
            inbox = "\(grouped(unread)) unread of \(grouped(total))"
        } else {
            inbox = Self.unknown
        }
        if let download = summary.download {
            downloaded = "Downloading… \(grouped(download.done)) of \(grouped(download.total))"
        } else if let total = summary.allMailMessages {
            downloaded = summary.downloadedMessages >= total
                ? "All headers downloaded"
                : "\(grouped(summary.downloadedMessages)) of \(grouped(total)) headers"
        } else {
            downloaded = Self.unknown
        }
        if let last = summary.lastSync {
            if abs(now.timeIntervalSince(last)) < 60 {
                lastSynced = "Just now"
            } else {
                let formatter = RelativeDateTimeFormatter()
                formatter.locale = locale
                formatter.unitsStyle = .full
                lastSynced = formatter.localizedString(for: last, relativeTo: now)
            }
        } else {
            lastSynced = Self.unknown
        }
        storage = summary.storageBytes.map { bytes in
            let formatter = ByteCountFormatter()
            formatter.countStyle = .file
            return formatter.string(fromByteCount: bytes)
        }
    }
}
