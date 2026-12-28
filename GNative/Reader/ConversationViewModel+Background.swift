import Foundation
import GNCore
import GNDesign
import GNWeb
import os
import SwiftUI

/// What the reader does behind the conversation on screen: the neighbours' and arrivals' documents, and the completion of a
/// conversation that was shown from the store before its downloads finished.
extension ConversationViewModel {
    // MARK: Neighbour prebuild

    /// How long a selection stays put before the neighbours are prepared, and how much is prepared per neighbour.
    static let prebuildDelay: Duration = .milliseconds(150)
    static let prebuildMessages = 3

    /// When the selection settles, builds the documents of the next and previous conversations into the cache, so J and K open
    /// them from memory. Local data only (see `ConversationProviding.localMessages`), low priority, and cancelled by the next
    /// selection (a build already running finishes and still fills the cache). At most two conversations of their last three messages.
    func prebuildNeighbours(_ keys: [ThreadKey], scheme: ColorScheme) {
        prebuildTask?.cancel()
        let keys = Array(keys.prefix(2))
        guard !keys.isEmpty else { return }
        prebuildTask = Task(priority: .utility) { [weak self] in
            try? await Task.sleep(for: Self.prebuildDelay)
            await self?.buildDocuments(for: keys, scheme: scheme)
        }
    }

    /// How many of a new-mail batch's conversations are prepared (the newest ones).
    static let arrivalThreads = 5

    /// Mail arrived (or its full body was stored) in these conversations: prepares their documents whose bodies are local, so opening
    /// one from the list or a notification finds it built. Local data only, low priority, not cancelled by a selection. Messages
    /// already prepared cost nothing (see `buildDocuments`). Batches that come in while one runs are queued behind it.
    func prebuildArrivals(_ keys: [ThreadKey], scheme: ColorScheme) {
        arrivalsQueue += keys.prefix(Self.arrivalThreads)
        guard arrivalsTask == nil, !arrivalsQueue.isEmpty else { return }
        arrivalsTask = Task(priority: .utility) { [weak self] in
            while let self, !arrivalsQueue.isEmpty {
                let batch = arrivalsQueue
                arrivalsQueue = []
                await buildDocuments(for: batch, scheme: scheme)
            }
            self?.arrivalsTask = nil
        }
    }

    /// Builds the documents of the last messages of `keys` that are in the store. A message whose document is still in the cache
    /// (same theme, same settings) is skipped before it is read or parsed, so a repeat run costs almost nothing.
    func buildDocuments(for keys: [ThreadKey], scheme: ColorScheme) async {
        let provider = provider
        let preventTracking = readingPreferences().preventTracking
        let appearance = MessageDocumentRecipe.appearance(scheme: scheme, darkMode: darkMode)
        for key in keys {
            let done = Set(prebuiltKeys.filter { _, cacheKey in
                cacheKey.appearance == appearance && cacheKey.preventTracking == preventTracking
                    && MessageDocumentCache.shared.cached(cacheKey) != nil
            }.keys)
            let messages = await provider.localMessages(for: key, last: Self.prebuildMessages, excluding: done)
            for local in messages {
                guard !Task.isCancelled else { return }
                let message = local.message
                let source = MessageDocumentRecipe.Source(
                    messageID: message.id, html: message.html, text: message.plainText, inlineIDs: Set(message.inline.keys),
                    index: local.index, quote: false
                )
                _ = await MessageDocumentRecipe.document(source, preventTracking: preventTracking, appearance: appearance, priority: .utility)
                if prebuiltKeys.count > 200 { prebuiltKeys = [:] }
                prebuiltKeys[message.id] = MessageDocumentRecipe.cacheKey(source, preventTracking: preventTracking, appearance: appearance)
            }
        }
    }

    /// Downloads what the conversation on screen is missing (older bodies, attachment previews) in a task tied to `key`. When it lands the
    /// reader refreshes in place (`refresh(with:)`: no blanking, no scroll jump, the open messages stay open).
    func beginCompletion(for key: ThreadKey, _ local: ConversationLoad) {
        completionTask?.cancel()
        completionTask = nil
        pendingBodies = local.pendingBodies
        guard local.needsCompletion else { return }
        let provider = provider
        completionTask = Task { [weak self] in
            let full = try? await provider.conversation(for: key)
            guard !Task.isCancelled, let self, currentKey == key else { return }
            completionTask = nil
            pendingBodies = []
            guard let full else { return }
            remember(full)
            refresh(with: full)
            Self.signposter.emitEvent("completionLanded", "\(GNLog.tag(key.threadID), privacy: .public)")
        }
    }

    /// The store of `accounts` changed while a conversation with missing bodies is on screen (the sync stored one): reads the store
    /// again, without the network, and swaps what arrived in place.
    func storeDidChange(accounts: Set<AccountID>) {
        guard let key = currentKey, accounts.contains(key.accountID), !pendingBodies.isEmpty, rereadTask == nil,
              case let .loaded(shown) = phase, shown.key == key else { return }
        let provider = provider
        rereadTask = Task { [weak self] in
            let local = try? await provider.localConversation(for: key)
            guard let self else { return }
            rereadTask = nil
            guard !Task.isCancelled, let local, currentKey == key else { return }
            remember(local.content)
            refresh(with: local.content)
            pendingBodies = local.pendingBodies.intersection(pendingBodies)
        }
    }
}
