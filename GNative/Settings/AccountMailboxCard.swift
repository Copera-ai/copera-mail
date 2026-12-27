import GNCore
import GNDesign
import SwiftUI

/// The account page's read-only "Mailbox" card: what the server says the account holds, how much of it is downloaded, and when it last synced.
/// It follows the sync: the counts and the download move as the events arrive (at most about three times a second).
struct AccountMailboxCard: View {
    let accountID: AccountID
    let admin: any AccountAdmin
    @State private var summary: AccountMailboxSummary?
    @State private var refresh: Task<Void, Never>?

    var body: some View {
        // The relative time moves on its own; the numbers move with the events.
        TimelineView(.periodic(from: .now, by: 30)) { timeline in
            let text = AccountMailboxText(summary ?? AccountMailboxSummary(), now: timeline.date)
            GNSettingsCard {
                row("Messages", text.messages)
                row("Inbox", text.inbox)
                row("Downloaded", text.downloaded)
                if let storage = text.storage { row("Stored on this Mac", storage) }
                row("Last synced", text.lastSynced)
            }
        }
        .task(id: accountID) { await follow() }
    }

    private func row(_ title: String, _ value: String) -> some View {
        GNSettingsRow(title) {
            Text(value).font(GNFont.control).foregroundStyle(GNToken.text2.color).monospacedDigit().textSelection(.enabled)
        }
        .accessibilityElement(children: .combine)
    }

    /// Reads once with the storage, then again after each burst of events (the storage keeps its first reading).
    private func follow() async {
        summary = await admin.mailboxSummary(for: accountID, includeStorage: true)
        for await _ in admin.mailboxUpdates(for: accountID) {
            guard refresh == nil else { continue }
            refresh = Task {
                try? await Task.sleep(for: .milliseconds(300))
                guard !Task.isCancelled else { return }
                var next = await admin.mailboxSummary(for: accountID, includeStorage: false)
                next?.storageBytes = summary?.storageBytes
                if let next { summary = next }
                refresh = nil
            }
        }
        refresh?.cancel()
        refresh = nil
    }
}
