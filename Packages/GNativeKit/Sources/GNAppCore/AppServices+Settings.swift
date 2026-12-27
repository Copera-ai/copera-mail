import Foundation
import GNCore
import GNStore

/// What the Settings window asks of the app services: the cache and the maintenance commands.
extension AppServices {
    /// "Reset Cache…": every account's local mail is deleted and downloaded again. The accounts, their colours, order and sign-ins stay.
    public func resetCache() async throws {
        let current = accounts
        for account in current {
            await coordinator.remove(account.id, purge: true)
            try await store.save(account: account)
            await launch(account)
        }
        hub.publish(Set(current.map(\.id)))
    }

    /// "Retry Failed User Actions": a sync pass of every account sends what is waiting in the queue again.
    public func retryFailedActions() async {
        await syncAll()
    }

    /// "Test Push Notifications": posts a local banner for the first account, with fictional text, to check the permission and the style.
    public func postTestNotification() async {
        guard let first = accounts.first else { return }
        await configuration.notificationCenter.post(MailNotification(
            id: "gn.test.\(UUID().uuidString)", title: "Copera Mail", body: "This is a test notification.",
            payload: NotificationPayload(accountID: first.id, mailbox: "INBOX", threadID: "gn-test"), hasCode: false
        ))
    }

    /// What each account takes on this Mac (the Advanced panel's bar).
    public func cacheUsage() async throws -> [AccountCacheUsage] {
        try await store.cacheUsage()
    }
}
