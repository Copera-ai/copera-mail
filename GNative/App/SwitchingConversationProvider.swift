import Foundation
import GNCore
import GNWeb
import Synchronization

/// The provider every reader uses: it answers with the fixtures until the real services are attached, then with the store.
final class SwitchingConversationProvider: ConversationProviding {
    private let current = Mutex<any ConversationProviding>(FixtureConversationProvider())

    func use(_ provider: any ConversationProviding) {
        current.withLock { $0 = provider }
    }

    func conversation(for key: ThreadKey) async throws -> ConversationContent {
        let provider = current.withLock { $0 }
        return try await provider.conversation(for: key)
    }

    func localConversation(for key: ThreadKey) async throws -> ConversationLoad {
        let provider = current.withLock { $0 }
        return try await provider.localConversation(for: key)
    }

    func recentInboxThreads(account: AccountID, limit: Int) async -> [ThreadKey] {
        let provider = current.withLock { $0 }
        return await provider.recentInboxThreads(account: account, limit: limit)
    }

    func localMessages(for key: ThreadKey, last count: Int, excluding: Set<String>) async -> [LocalMessage] {
        let provider = current.withLock { $0 }
        return await provider.localMessages(for: key, last: count, excluding: excluding)
    }
}
