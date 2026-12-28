import Foundation
import GNCore
import GNWeb

/// Where the reader gets a conversation from. SW-33 implements it over GNStore; the fixtures implement it today.
protocol ConversationProviding: Sendable {
    /// The complete conversation: downloads what the sync has not stored yet (bodies, attachment previews). May take as long as the
    /// network does, so the reader only uses it behind what `localConversation` already showed.
    func conversation(for key: ThreadKey) async throws -> ConversationContent
    /// What the store has now, never waiting on the network: messages whose body is local are built fully, the others as headers with
    /// their snippet and listed in `pendingBodies`. Only when nothing about the thread is stored yet does it fall back to the full load.
    func localConversation(for key: ThreadKey) async throws -> ConversationLoad
    /// The newest Inbox conversations of an account, to prepare their documents when mail arrives.
    func recentInboxThreads(account: AccountID, limit: Int) async -> [ThreadKey]
    /// The last `count` messages of a conversation whose bodies are already in the local store, with their position in the full
    /// conversation. Never goes to the network (no download of bodies, no previews): a message whose body is not local is left out.
    /// Only used to prepare documents ahead of time.
    func localMessages(for key: ThreadKey, last count: Int, excluding: Set<String>) async -> [LocalMessage]
}

extension ConversationProviding {
    func localMessages(for key: ThreadKey, last count: Int, excluding: Set<String>) async -> [LocalMessage] { [] }
    func localConversation(for key: ThreadKey) async throws -> ConversationLoad { ConversationLoad(content: try await conversation(for: key)) }
    func recentInboxThreads(account: AccountID, limit: Int) async -> [ThreadKey] { [] }
}

/// A conversation read from the store without the network, and what is still missing from it.
struct ConversationLoad: Sendable {
    var content: ConversationContent
    /// Messages shown as header and snippet because their body is not stored yet.
    var pendingBodies: Set<String> = []
    /// Something (a body or an attachment preview) is still to be downloaded: the reader completes the conversation in the background.
    var needsCompletion = false
}

/// A message read from the local store, and its index in the conversation (the index is part of its document's cache key).
struct LocalMessage: Sendable {
    var index: Int
    var message: ConversationMessage
}
