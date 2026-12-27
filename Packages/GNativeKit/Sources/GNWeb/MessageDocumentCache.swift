import Foundation

/// Prepared message documents, kept so a conversation opened again skips the sanitising, and built off the main actor so the
/// first open does not freeze the reader. Bounded by entries and by the size of the HTML (about 24 MB), least recently used out.
@MainActor
public final class MessageDocumentCache {
    /// Everything a document depends on. A new theme, dark-mode choice, quote toggle or content gives a new key.
    public struct Key: Hashable, Sendable {
        public var messageID: String
        public var index: Int
        public var htmlLength: Int
        public var textLength: Int
        public var quote: Bool
        public var preventTracking: Bool
        public var inlineContentIDs: Set<String>
        public var appearance: MessageAppearance

        public init(
            messageID: String, index: Int, htmlLength: Int, textLength: Int, quote: Bool, preventTracking: Bool,
            inlineContentIDs: Set<String>, appearance: MessageAppearance
        ) {
            self.messageID = messageID
            self.index = index
            self.htmlLength = htmlLength
            self.textLength = textLength
            self.quote = quote
            self.preventTracking = preventTracking
            self.inlineContentIDs = inlineContentIDs
            self.appearance = appearance
        }
    }

    public static let shared = MessageDocumentCache()

    private let maxEntries: Int
    private let maxBytes: Int
    private var documents: [Key: MessageDocument] = [:]
    /// Least recently used first.
    private var order: [Key] = []
    private var bytes = 0
    private var building: [Key: Task<MessageDocument, Never>] = [:]

    public init(maxEntries: Int = 24, maxBytes: Int = 24_000_000) {
        self.maxEntries = maxEntries
        self.maxBytes = maxBytes
    }

    public var count: Int { documents.count }
    public var totalBytes: Int { bytes }

    /// The cached document, marking it as recently used.
    public func cached(_ key: Key) -> MessageDocument? {
        guard let document = documents[key] else { return nil }
        touch(key)
        return document
    }

    /// The document for `key`: from the cache, from a build already running, or built on a background task by `build`.
    /// `priority` is the priority of the build; the neighbour prebuild uses a low one so it never competes with an open the user waits for.
    public func document(
        for key: Key, priority: TaskPriority = .userInitiated, build: @escaping @Sendable () -> MessageDocument
    ) async -> MessageDocument {
        if let hit = cached(key) { return hit }
        if let running = building[key] { return await running.value }
        // Detached on purpose: the sanitising is CPU-bound and must not run on the main actor. It finishes (and fills the
        // cache) even when the caller that asked for it was cancelled by a newer selection.
        let task = Task.detached(priority: priority) { build() }
        building[key] = task
        let document = await task.value
        building[key] = nil
        insert(document, for: key)
        return document
    }

    public func removeAll() {
        documents = [:]
        order = []
        bytes = 0
    }

    private func touch(_ key: Key) {
        if let position = order.firstIndex(of: key) { order.remove(at: position) }
        order.append(key)
    }

    private func insert(_ document: MessageDocument, for key: Key) {
        if let old = documents[key] { bytes -= old.html.utf8.count }
        documents[key] = document
        bytes += document.html.utf8.count
        touch(key)
        while (documents.count > maxEntries || bytes > maxBytes) && order.count > 1 {
            let oldest = order.removeFirst()
            if let removed = documents.removeValue(forKey: oldest) { bytes -= removed.html.utf8.count }
        }
    }
}

/// A few ready web views. Creating a `WKWebView` per selection is the slow part of opening a message, so a body takes one from
/// here and gives it back (blank, listeners off) when it goes away.
@MainActor
public final class MessageWebControllerPool {
    public static let shared = MessageWebControllerPool()

    private let capacity: Int
    private var spare: [MessageWebController] = []

    public init(capacity: Int = 3) { self.capacity = capacity }

    public var spareCount: Int { spare.count }

    public func take() -> MessageWebController { spare.popLast() ?? MessageWebController() }

    public func give(_ controller: MessageWebController) {
        guard spare.count < capacity, !spare.contains(where: { $0 === controller }) else { return }
        controller.recycle()
        spare.append(controller)
    }

    /// Creates spare web views ahead of time (idle moments), so the next selection does not pay for them.
    public func warm(_ count: Int = 2) {
        while spare.count < min(count, capacity) {
            let controller = MessageWebController()
            controller.recycle()
            spare.append(controller)
        }
    }
}
