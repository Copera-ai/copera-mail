import Foundation
import GNAppCore
import GNAvatar
import GNCore
import GNMime
import GNStore
import GNWeb

/// Builds the reader's `ConversationContent` from the store: the sync keeps Gmail's `full` message, GNMime reads it, and what the
/// reader shows (quoted text, unsubscribe, sign-in code, attachments, avatars) is decided here, never in the view.
struct LiveConversationProvider: ConversationProviding {
    enum Failure: Error { case notFound }

    /// Inline images larger than this are not fetched for the page (they load when the user opens the attachment).
    static let maxInlineBytes = 4_000_000
    /// Image attachments up to this size get a thumbnail.
    static let maxPreviewBytes = 2_500_000

    let services: AppServices
    var avatars: AvatarResolver? = LiveConversationProvider.sharedAvatars

    static let sharedAvatars: AvatarResolver? = {
        AvatarResolver(directory: AppIdentity.current.dataDirectory.appendingPathComponent("avatars", isDirectory: true))
    }()

    /// The complete conversation: downloads the bodies the pages left out and the attachment previews first. The reader runs it
    /// behind `localConversation`, never in front of it.
    func conversation(for key: ThreadKey) async throws -> ConversationContent {
        // Pages download headers and snippets only; the bodies of a conversation come when it is opened.
        await services.ensureFullThread(account: key.accountID, threadID: key.threadID)
        return try await read(key, local: false).content
    }

    /// Reads the store and nothing else. Messages without a stored body are headers with their snippet; attachment previews are only
    /// the ones already cached. A thread with nothing stored yet (a search hit, a link) is the one case that still downloads first.
    func localConversation(for key: ThreadKey) async throws -> ConversationLoad {
        if (try? await services.mailStore.messages(accountID: key.accountID, threadID: key.threadID))?.isEmpty ?? true {
            await services.ensureFullThread(account: key.accountID, threadID: key.threadID)
            return try await read(key, local: false)
        }
        return try await read(key, local: true)
    }

    func recentInboxThreads(account: AccountID, limit: Int) async -> [ThreadKey] {
        guard let page = try? await services.mailStore.threads(in: .label(account, SystemLabel.inbox), limit: limit) else { return [] }
        return page.threads.map { ThreadKey(accountID: account, threadID: $0.id) }
    }

    /// `local`: no network at all (bodies and previews come from the store only); otherwise the previews may be downloaded.
    private func read(_ key: ThreadKey, local: Bool) async throws -> ConversationLoad {
        let store = services.mailStore
        let stored = try await store.messages(accountID: key.accountID, threadID: key.threadID)
        guard !stored.isEmpty, let account = await services.account(key.accountID) else { throw Failure.notFound }
        let thread = try await store.thread(accountID: key.accountID, id: key.threadID)
        let labels = (try? await store.labels(accountID: key.accountID)) ?? []
        let snooze = try? await store.snooze(accountID: key.accountID, threadID: key.threadID)
        let me = account.email.lowercased()

        var messages: [ConversationMessage] = []
        var pendingBodies: Set<String> = []
        var missingPreviews = false
        for message in stored {
            let content = await services.messageContent(account: account.id, messageID: message.id)
            if content == nil { pendingBodies.insert(message.id) }
            let built = await build(message, account: account.id, me: me, content: content, previews: local ? .cached : .download)
            if built.missingPreview { missingPreviews = true }
            messages.append(built.message)
        }
        let labelIDs = Set(thread?.labelIDs ?? stored.flatMap(\.labelIDs))
        let chips = labels.filter { $0.kind == .user && labelIDs.contains($0.id) }
            .map { ConversationChip(id: $0.id, title: $0.name, colorHex: $0.colorBackground) }
        let content = ConversationContent(
            key: key, subject: thread?.subject ?? stored.last?.subject ?? "", accountName: account.name,
            mailbox: Self.mailboxName(labelIDs), labelIDs: labelIDs, labels: chips, messages: messages, snoozedUntil: snooze?.until,
            meName: account.name, meEmail: account.email
        )
        return ConversationLoad(content: content, pendingBodies: pendingBodies, needsCompletion: !pendingBodies.isEmpty || missingPreviews)
    }

    /// Reads only what the sync already stored: no body download, no attachment previews, no network. A message whose body is not
    /// in the store is left out. The messages are only used to prepare their documents.
    func localMessages(for key: ThreadKey, last count: Int, excluding: Set<String>) async -> [LocalMessage] {
        guard count > 0, let stored = try? await services.mailStore.messages(accountID: key.accountID, threadID: key.threadID),
              let account = await services.account(key.accountID) else { return [] }
        let me = account.email.lowercased()
        var result: [LocalMessage] = []
        var seen = 0
        for (index, message) in stored.enumerated().reversed() {
            guard seen < count, !Task.isCancelled else { break }
            // Already prepared: no read, no parse, but it still counts as one of the last messages.
            if excluding.contains(message.id) { seen += 1; continue }
            guard let content = await services.messageContent(account: account.id, messageID: message.id) else { continue }
            let built = await build(message, account: account.id, me: me, content: content, previews: .none)
            seen += 1
            result.append(LocalMessage(index: index, message: built.message))
        }
        return result.reversed()
    }

    /// Where an attachment's preview bytes may come from.
    private enum Previews {
        /// Not at all (the prebuild never shows them).
        case none
        /// Only the copy the store already has; a missing one is reported and fills in later.
        case cached
        /// The store, else Gmail.
        case download
    }

    private func build(
        _ message: Message, account: AccountID, me: String, content: MessageContent?, previews: Previews
    ) async -> (message: ConversationMessage, missingPreview: Bool) {
        let html = content?.html
        let plain = content?.plainText ?? HTMLText.decodeSnippet(message.snippet)
        let htmlSplit = html.map(QuoteDetector.splitHTML)
        let textSplit = (html == nil && content?.text != nil) ? QuoteDetector.splitText(plain) : nil
        let inline = await inlineResources(of: content, html: html, account: account, messageID: message.id)
        let (attachments, missingPreview) = previews == .none ? ([], false) : await attachmentList(message, account: account, previews: previews)
        let unsubscribe = content.flatMap { Unsubscribe.parse($0.headers) }.flatMap(Self.map)
        let found = content?.loginCode
            ?? LoginCodeDetector.detect(subject: message.subject, text: plain, sender: message.from?.email)
        let sender = Self.participant(message.from, me: me)
        let isDraft = message.labelIDs.contains(SystemLabel.draft)
        // A draft shows only what the user wrote, never the quoted original; empty when there is none.
        let draftText = html.map { QuoteDetector.draftText(html: $0).text }
            ?? textSplit?.body.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        let built = ConversationMessage(
            id: message.id, sender: sender, to: message.to.map { Self.participant($0, me: me) }, cc: message.cc.map { Self.participant($0, me: me) },
            date: message.dateHeader ?? message.internalDate, html: htmlSplit?.body,
            plainText: textSplit?.body ?? plain, snippet: isDraft ? draftText : HTMLText.decodeSnippet(message.snippet),
            attachments: attachments, inline: inline,
            isStarred: message.labelIDs.contains(SystemLabel.starred), isUnread: message.isUnread, isDraft: isDraft,
            quotedHTML: htmlSplit?.quoted, quotedText: textSplit?.quoted, unsubscribe: unsubscribe, loginCode: found?.code, loginLink: found?.link,
            avatarURL: message.from.flatMap { avatars?.avatar(for: $0.email)?.fileURL }
        )
        return (built, missingPreview)
    }

    private func inlineResources(of content: MessageContent?, html: String?, account: AccountID, messageID: String) async -> [String: InlineResource] {
        guard let content, let html, html.localizedCaseInsensitiveContains("cid:") else { return [:] }
        var result: [String: InlineResource] = [:]
        for image in content.inlineImages where image.size <= Self.maxInlineBytes {
            if let data = await services.inlineImageData(account: account, messageID: messageID, image: image) {
                result[image.contentID] = InlineResource(data: data, mimeType: image.contentType)
            }
        }
        return result
    }

    private func attachmentList(
        _ message: Message, account: AccountID, previews: Previews
    ) async -> (list: [ConversationAttachment], missingPreview: Bool) {
        var list: [ConversationAttachment] = []
        var missing = false
        for attachment in message.attachments where !attachment.isInline && !attachment.filename.isEmpty {
            var preview: Data?
            if attachment.mimeType.hasPrefix("image/"), attachment.size <= Self.maxPreviewBytes {
                if previews == .download {
                    preview = try? await services.attachmentData(account: account, messageID: message.id, partID: attachment.partID)
                } else {
                    preview = (try? await services.mailStore.attachmentData(accountID: account, messageID: message.id, partID: attachment.partID))
                    if preview == nil { missing = true }
                }
            }
            list.append(ConversationAttachment(
                id: attachment.partID, filename: attachment.filename, byteCount: attachment.size, mimeType: attachment.mimeType, previewData: preview
            ))
        }
        return (list, missing)
    }

    static func participant(_ address: EmailAddress?, me: String) -> ConversationParticipant {
        guard let address else { return ConversationParticipant(name: "", email: "") }
        return ConversationParticipant(name: address.name ?? "", email: address.email, isMe: address.email.lowercased() == me)
    }

    static func map(_ value: Unsubscribe) -> ConversationUnsubscribe? {
        if let url = value.oneClick { return .oneClick(url) }
        if let url = value.http { return .web(url) }
        if let mail = value.mailto { return .mailto(address: mail.address, subject: mail.subject) }
        return nil
    }

    static func mailboxName(_ labels: Set<String>) -> String {
        if labels.contains(SystemLabel.trash) { return "Trash" }
        if labels.contains(SystemLabel.spam) { return "Spam" }
        if labels.contains(SystemLabel.inbox) { return "Inbox" }
        if labels.contains(SystemLabel.draft) { return "Drafts" }
        if labels.contains(SystemLabel.sent) { return "Sent" }
        return "All Mail"
    }
}
