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

    func localMessages(for key: ThreadKey, last count: Int) async -> [LocalMessage] {
        let provider = current.withLock { $0 }
        return await provider.localMessages(for: key, last: count)
    }
}
