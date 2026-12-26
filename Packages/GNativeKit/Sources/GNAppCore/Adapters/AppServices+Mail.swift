import Foundation
import GNCore
import GNMime
import GNStore

/// What the reader and the composer need from the store and Gmail, behind the account boundary: every call names its account.
extension AppServices {
    /// The parsed message (body, inline images, attachments) from the copy the sync stored. `nil` when it was never downloaded.
    public func messageContent(account: AccountID, messageID: String) async -> MessageContent? {
        guard let data = try? await store.body(accountID: account, messageID: messageID, format: .full) else { return nil }
        return try? MessageReader.parseRaw([UInt8](data))
    }

    /// Downloads the bodies of a conversation that the lists showed by headers only. A failure (offline) leaves the snippets.
    public func ensureFullThread(account: AccountID, threadID: String) async {
        try? await sync(for: account)?.loadFullThread(id: threadID)
    }

    /// The user scrolled or paged a list: every account's background prefetch stays quiet for a few seconds.
    public func noteUserActivity() async {
        for id in await coordinator.accountIDs { await coordinator.sync(for: id)?.noteUserActivity() }
    }

    /// An attachment's bytes (`partID` is the MIME part path): the cached copy, or cut out of the message (downloaded first if needed).
    public func attachmentData(account: AccountID, messageID: String, partID: String) async throws -> Data {
        if let cached = try? await store.attachmentData(accountID: account, messageID: messageID, partID: partID) { return cached }
        guard let sync = await sync(for: account) else { throw AppServicesError.unknownAccount }
        return try await sync.attachmentBytes(messageID: messageID, partID: partID)
    }

    /// Bytes of an image the HTML references with `cid:`.
    public func inlineImageData(account: AccountID, messageID: String, image: InlineImage) async -> Data? {
        Data(image.data)
    }

    /// The message as Gmail sent it (RFC 822 source): for "Raw Source" and "Forward as Attachment".
    public func rawMessage(account: AccountID, messageID: String) async throws -> Data {
        guard let sync = await sync(for: account) else { throw AppServicesError.unknownAccount }
        return try await sync.rawMessage(messageID: messageID)
    }

    /// The addresses the account can send from: its own address. (Gmail's aliases are not available over IMAP and SMTP.)
    public func senderAddresses(for id: AccountID) async -> [SenderAddress] {
        guard let account = account(id) else { return [] }
        return [SenderAddress(email: account.email, name: nil, isAlias: false)]
    }
}

/// One address of an account that can be used in From.
public struct SenderAddress: Hashable, Sendable {
    public var email: String
    public var name: String?
    public var isAlias: Bool

    public init(email: String, name: String?, isAlias: Bool) {
        self.email = email
        self.name = name
        self.isAlias = isAlias
    }
}
