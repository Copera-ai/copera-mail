import Foundation
import GNCore
import GNStore

/// What an account's Settings page reads: the stored server counts, the download in flight and the last sync.
extension AppServices {
    /// Updates of every account (an event names the accounts that moved); the page keeps the ones of its own account.
    public nonisolated func accountUpdates() -> AsyncStream<DataSourceUpdate> { hub.stream() }

    /// The account's mailbox numbers. `includeStorage` also measures the cached bodies and attachments (a scan of the blobs: ask once,
    /// not on every event). `nil` for an account that is not here.
    public func mailboxSummary(for id: AccountID, includeStorage: Bool) async -> AccountMailboxSummary? {
        guard account(id) != nil else { return nil }
        let counts = (try? await store.mailboxCounts(accountID: id)) ?? [:]
        let inbox = counts[SystemLabel.inbox]
        let storage = includeStorage ? (try? await store.cacheUsage(accountID: id))?.blobBytes : nil
        return AccountMailboxSummary(
            allMailMessages: counts[MailStore.allMailCountKey]?.messages,
            inboxMessages: inbox?.messages,
            inboxUnread: inbox?.unread,
            downloadedMessages: (try? await store.messageCount(accountID: id)) ?? 0,
            download: progress[id].map { .init(done: $0.done, total: $0.total) },
            lastSync: lastSync[id],
            storageBytes: storage
        )
    }
}
