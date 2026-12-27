import GNCore

/// The numbers the window shows from the server (IMAP STATUS), as the list header's subtitle.
extension MainWindowModel {
    var listSubtitle: String {
        let rows = selection.rows
        if isSearching { return rows.count == 1 ? "1 result" : "\(rows.count) results" }
        if let sizes = serverSizes {
            let messages = sizes.messages == 1 ? "1 message" : "\(groupedCount(sizes.messages)) messages"
            return sizes.unread > 0 ? "\(messages) · \(groupedCount(sizes.unread)) unread" : messages
        }
        let unread = rows.filter(\.isUnread).count
        return unread > 0 ? "\(unread) unread" : ""
    }

    /// The server's exact message and unread totals of the mailbox or label on screen, summed over the accounts of the scope.
    /// `nil` until the server has answered for every account in scope, and for virtual mailboxes (Starred, Snoozed).
    private var serverSizes: (messages: Int, unread: Int)? {
        let included = selection.visibleAccountIDs
        switch selection.mailbox {
        case let .system(box):
            guard let item = mailboxes.first(where: { $0.mailbox == box }) else { return nil }
            let stats = item.stats.filter { included.contains($0.accountID) }
            guard !stats.isEmpty, stats.count == included.count else { return nil }
            return (stats.reduce(0) { $0 + $1.messages }, stats.reduce(0) { $0 + $1.unread })
        case let .label(account, id):
            guard let label = labels[account]?.first(where: { $0.id == id }), let messages = label.messages else { return nil }
            return (messages, label.unread)
        }
    }
}
