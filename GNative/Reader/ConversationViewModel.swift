import Foundation
import GNCore
import GNDesign
import GNWeb
import Observation
import os
import SwiftUI

/// Presentation state of the conversation reader. It knows nothing about the store: it loads a
/// `ConversationContent` and reports what the user does as typed `ConversationIntent`s.
@MainActor
@Observable
final class ConversationViewModel {
    enum Phase: Equatable {
        case none
        case loading(ThreadKey)
        case failed(ThreadKey)
        case loaded(ConversationContent)
    }

    /// What happened to the reply the user is writing.
    enum ReplyProgress: Equatable {
        case editing
        case sending
        case failed
    }

    private(set) var phase: Phase = .none
    private(set) var currentKey: ThreadKey?
    /// Messages open as cards.
    var open: Set<String> = []
    /// "Show N earlier messages" was used.
    var showEarlier = false
    /// Messages whose recipients line is expanded ("to me ⌄").
    var detailsOpen: Set<String> = []
    /// Messages for which the user chose "Load images".
    private(set) var imagesLoaded: Set<String> = []
    var isOffline = false
    /// Messages whose quoted text is expanded ("•••").
    var quoteOpen: Set<String> = []
    /// Quick replies written by the AI (Settings › AI); `nil` until they arrive, then they replace the content's own.
    private(set) var aiSuggestions: [String]?
    /// Produces the suggestions (or "More ideas": `previous` are the ones already shown). The host sets it when AI is set up.
    var suggestionLoader: (@MainActor (ConversationContent, [String]) async -> [String])?
    /// "Summarize" in ⋯.
    enum SummaryState: Equatable {
        case none
        case loading
        case text(String)
        case failed
        case needsSetup
    }

    private(set) var summary: SummaryState = .none
    var replyText = "" {
        didSet {
            guard replyText != oldValue else { return }
            if let currentKey { drafts[currentKey] = replyText }
            if progress == .failed { progress = .editing }
        }
    }
    private(set) var progress: ReplyProgress = .editing
    var isReplyFocused = false
    var replyAll = false
    var fromAccount: AccountID?
    // Find (⌘F) and zoom (⌘+, ⌘−, ⌘0) of the message bodies.
    var isFinding = false
    var findText = ""
    private(set) var findMiss = false
    private var userZoom: CGFloat = 1
    /// Settings › Appearance › Text Size, multiplied by the user's own zoom (⌘+ / ⌘−).
    var baseZoom: CGFloat = 1
    var zoom: CGFloat { userZoom * baseZoom }
    /// Settings › Reading & Privacy › "Message appearance in Dark Mode" (the host sets it).
    var darkMode: MessageDarkMode = .automatic
    /// "View in Light" / "View in Dark" per message, for as long as the conversation is open (not persisted).
    private(set) var lookOverrides: [String: MessageDarkMode] = [:]
    /// Messages that are on a light paper card in the dark theme right now (the body view reports it).
    private(set) var paperMessages: Set<String> = []

    func darkMode(for messageID: String) -> MessageDarkMode { lookOverrides[messageID] ?? darkMode }
    func isOnPaper(_ messageID: String) -> Bool { paperMessages.contains(messageID) }
    func setPaper(_ paper: Bool, for messageID: String) {
        if paper { paperMessages.insert(messageID) } else { paperMessages.remove(messageID) }
    }

    /// ⋯ › View in Light / View in Dark: flips what the message shows now.
    func toggleLook(for messageID: String) {
        lookOverrides[messageID] = isOnPaper(messageID) ? .automatic : .alwaysLight
    }

    /// View › Show with Light Background: flips every open message.
    func toggleLightBackground() {
        for id in content?.messages.map(\.id) ?? [] where open.contains(id) { toggleLook(for: id) }
    }
    /// The last intent sent to the app (also what previews and captures read).
    private(set) var lastIntent: ConversationIntent?

    let calendar: Calendar
    private let clock: @MainActor () -> Date
    let provider: any ConversationProviding
    /// The host (main window, message window, SW-33) handles intents here.
    var onIntent: (ConversationIntent) -> Void = { _ in }
    private var drafts: [ThreadKey: String] = [:]
    private var loadTask: Task<Void, Never>?
    /// The idle-time build of the neighbours' documents; cancelled by the next selection.
    var prebuildTask: Task<Void, Never>?
    /// The idle-time build of the documents of mail that just arrived (not cancelled by selections), and when it last ran.
    var arrivalsTask: Task<Void, Never>?
    var arrivalsQueue: [ThreadKey] = []
    /// The cache key of each message document the prebuild made, to skip what is still cached.
    var prebuiltKeys: [String: MessageDocumentCache.Key] = [:]
    /// The download of what the shown conversation is missing, and the re-read of the store while it runs.
    var completionTask: Task<Void, Never>?
    var rereadTask: Task<Void, Never>?
    /// Messages of the shown conversation that are header and snippet only until their body arrives.
    var pendingBodies: Set<String> = []
    /// Marks the moment the background completion lands (Instruments > os_signpost, category `reader`).
    static let signposter = OSSignposter(subsystem: GNLog.subsystem, category: "reader")
    /// The conversation being loaded while the previous one is still shown.
    private(set) var pendingKey: ThreadKey?
    private var contentCache: [ThreadKey: ConversationContent] = [:]
    private var contentOrder: [ThreadKey] = []
    private var heights: [String: CGFloat] = [:]
    /// Web views of the previous conversation that are still on screen until their views go away.
    private var retiring: [String: MessageWebController] = [:]
    /// Signpost intervals of the conversation being shown (see `ReaderTrace`).
    private var selectInterval: ReaderTrace.Interval?
    private var visibleInterval: ReaderTrace.Interval?
    /// One web view per open message, created on demand and dropped when the message collapses or the thread changes.
    private var bodies: [String: MessageWebController] = [:]
    private var findCursor = 0

    var now: Date { clock() }

    init(provider: any ConversationProviding, calendar: Calendar = .current, clock: @escaping @MainActor () -> Date = { Date() }) {
        self.provider = provider
        self.calendar = calendar
        self.clock = clock
    }

    var content: ConversationContent? {
        if case let .loaded(content) = phase { return content }
        return nil
    }

    // MARK: Loading

    /// How long a conversation may take before the reader shows "Loading conversation…"; until then the previous one stays.
    static let loadingDelay: Duration = .milliseconds(250)
    private static let cacheLimit = 6

    /// Shows a conversation (or nothing). Loading runs in the background; the previous conversation stays on screen until the
    /// new one is ready (a conversation seen before is shown at once from memory and refreshed behind the scenes).
    func show(_ key: ThreadKey?) {
        prebuildTask?.cancel()
        guard let key else {
            loadTask?.cancel()
            completionTask?.cancel()
            completionTask = nil
            pendingKey = nil
            currentKey = nil
            phase = .none
            return
        }
        if key == pendingKey { return }
        if key == currentKey, phase != .none {
            // Back to the one on screen while another was loading.
            loadTask?.cancel()
            pendingKey = nil
            return
        }
        loadTask?.cancel()
        loadTask = Task { await load(key) }
    }

    /// A message body reported its height: the first one ends the "body visible" interval of the selection.
    func bodyDidReport() {
        guard let interval = visibleInterval else { return }
        visibleInterval = nil
        ReaderTrace.end(interval)
    }

    /// Loads and waits (captures and "Try Again" use it).
    func load(_ key: ThreadKey) async {
        pendingKey = key
        let tag = GNLog.tag(key.threadID)
        selectInterval = ReaderTrace.begin(.select, tag: tag)
        visibleInterval = ReaderTrace.begin(.bodyVisible, tag: tag)
        var spinner: Task<Void, Never>?
        if let cached = contentCache[key] {
            commit(cached, key: key)
        } else {
            spinner = Task { [weak self] in
                try? await Task.sleep(for: Self.loadingDelay)
                guard !Task.isCancelled, let self, pendingKey == key, currentKey != key else { return }
                beginLoading(key)
            }
        }
        defer { spinner?.cancel() }
        do {
            let loading = ReaderTrace.begin(.load, tag: tag)
            // The store only: the conversation is on screen without waiting for the network. What is missing downloads behind it.
            let local = try await provider.localConversation(for: key)
            let content = local.content
            ReaderTrace.end(loading)
            guard !Task.isCancelled, pendingKey == key else { return }
            pendingKey = nil
            remember(content)
            if case let .loaded(shown) = phase, shown.key == key {
                refresh(with: content)
            } else {
                commit(content, key: key)
            }
            beginCompletion(for: key, local)
        } catch {
            guard !Task.isCancelled, pendingKey == key else { return }
            pendingKey = nil
            if case let .loaded(shown) = phase, shown.key == key { return }
            contentCache[key] = nil
            currentKey = key
            resetViewState()
            phase = .failed(key)
        }
    }

    /// The reader state for a conversation that is taking long: the loading state (from here the previous one is gone).
    private func beginLoading(_ key: ThreadKey) {
        currentKey = key
        resetViewState()
        replyText = drafts[key] ?? ""
        phase = .loading(key)
    }

    /// Puts a conversation on screen in one step: view state reset, draft restored, content shown.
    private func commit(_ content: ConversationContent, key: ThreadKey) {
        currentKey = key
        resetViewState()
        replyText = drafts[key] ?? ""
        open = ConversationLayout.initiallyOpen(content.messages)
        fromAccount = key.accountID
        aiSuggestions = nil
        summary = .none
        phase = .loaded(content)
        if let interval = selectInterval { selectInterval = nil; ReaderTrace.end(interval) }
        refreshSuggestions()
        MessageWebControllerPool.shared.warm(2)
    }

    /// Fresher content of the conversation already on screen: swapped in place, keeping what the user opened and typed.
    func refresh(with content: ConversationContent) {
        guard case let .loaded(shown) = phase, shown != content else { return }
        let known = Set(shown.messages.map(\.id))
        if content.messages.contains(where: { !known.contains($0.id) }) { open = ConversationLayout.initiallyOpen(content.messages) }
        phase = .loaded(content)
    }

    func remember(_ content: ConversationContent) {
        contentCache[content.key] = content
        contentOrder.removeAll { $0 == content.key }
        contentOrder.append(content.key)
        while contentOrder.count > Self.cacheLimit { contentCache[contentOrder.removeFirst()] = nil }
    }

    /// Last heights of message bodies, so a conversation opened again starts at the right size instead of growing.
    func knownHeight(_ id: String) -> CGFloat? { heights[id] }

    func rememberHeight(_ height: CGFloat, for id: String) {
        if heights.count > 200 { heights = [:] }
        heights[id] = height
    }

    func retryLoad() {
        guard let key = currentKey else { return }
        perform(.retryLoad(key))
        phase = .loading(key)
        loadTask?.cancel()
        loadTask = Task { await load(key) }
    }

    private func resetViewState() {
        completionTask?.cancel()
        completionTask = nil
        rereadTask?.cancel()
        rereadTask = nil
        pendingBodies = []
        for (id, controller) in bodies { retiring[id] = controller }
        bodies = [:]
        open = []
        showEarlier = false
        detailsOpen = []
        imagesLoaded = []
        progress = .editing
        isReplyFocused = false
        replyAll = false
        isFinding = false
        findText = ""
        findMiss = false
        findCursor = 0
    }

    // MARK: Layout

    var entries: [ConversationEntry] {
        guard let content else { return [] }
        return ConversationLayout.entries(messages: content.messages, open: open, showEarlier: showEarlier, calendar: calendar)
    }

    var isNewDraft: Bool { content.map { ConversationLayout.isNewDraft($0.messages) } ?? false }

    var replyState: ReplyState {
        switch progress {
        case .sending: .sending
        case .failed: .failed
        case .editing:
            if isOffline && !replyText.isEmpty { .queuedOffline } else if !replyText.isEmpty || isReplyFocused { .inProgress } else { .idle }
        }
    }

    /// The message is shown as header and snippet while its body downloads.
    func isLoadingBody(_ id: String) -> Bool { pendingBodies.contains(id) }

    func message(_ id: String) -> ConversationMessage? { content?.messages.first { $0.id == id } }

    /// A reply draft of mine was clicked: its text goes into the reply box, which takes the focus.
    func openDraft(_ id: String) {
        guard let message = message(id), message.isDraft else { return }
        if replyText.isEmpty { replyText = message.snippet.trimmingCharacters(in: .whitespacesAndNewlines) }
        isReplyFocused = true
    }

    func toggleOpen(_ id: String) {
        if open.contains(id) { open.remove(id) } else { open.insert(id) }
    }

    func toggleDetails(_ id: String) {
        if detailsOpen.contains(id) { detailsOpen.remove(id) } else { detailsOpen.insert(id) }
    }

    /// Unfolds the earlier messages in place; the user then opens whichever one they want.
    func expandEarlier() { showEarlier = true }

    // MARK: Remote content

    /// Senders whose images load without asking ("Always load from this sender"): the choice is kept between launches.
    static let trustedSendersKey = "gn.pref.remote-image-senders"
    private(set) var trustedSenders: Set<String> = Set(UserDefaults.standard.stringArray(forKey: ConversationViewModel.trustedSendersKey) ?? [])

    func loadImages(for id: String) {
        imagesLoaded.insert(id)
        if let sender = message(id)?.sender.email.lowercased(), !sender.isEmpty, !(message(id)?.sender.isMe ?? true) {
            trustedSenders.insert(sender)
            UserDefaults.standard.set(trustedSenders.sorted(), forKey: Self.trustedSendersKey)
        }
    }

    /// Settings › Reading, read when a message is shown so a change applies to the next one. Hosts and tests may replace it.
    var readingPreferences: @MainActor () -> ReadingPreferences = { PreferencesStorage().loadReading() }

    /// Remote images load unless the thread is in Spam or the user prevents them everywhere; "Load images" and trusted
    /// senders override either block.
    func remoteContent(for id: String) -> RemoteContent {
        if imagesLoaded.contains(id) { return .imagesAllowed }
        if let sender = message(id)?.sender.email.lowercased(), trustedSenders.contains(sender) { return .imagesAllowed }
        guard let content else { return .blocked }
        return RemoteContentPolicy.mode(
            labelIDs: content.labelIDs, mailbox: content.mailbox, preventRemoteImages: readingPreferences().preventRemoteImages
        )
    }

    // MARK: Quotes, AI

    func toggleQuote(_ id: String) {
        if quoteOpen.contains(id) { quoteOpen.remove(id) } else { quoteOpen.insert(id) }
    }

    var suggestions: [String] { aiSuggestions ?? content?.suggestions ?? [] }

    func refreshSuggestions(more: Bool = false) {
        guard let content, let suggestionLoader else { return }
        let previous = more ? suggestions : []
        let key = content.key
        Task { [weak self] in
            let list = await suggestionLoader(content, previous)
            guard let self, currentKey == key, !list.isEmpty else { return }
            aiSuggestions = list
        }
    }

    func setSummary(_ state: SummaryState) { summary = state }

    // MARK: Intents

    func perform(_ intent: ConversationIntent) {
        lastIntent = intent
        onIntent(intent)
    }

    func reply(to messageID: String, all: Bool) {
        guard let key = currentKey else { return }
        replyAll = all
        isReplyFocused = true
        perform(all ? .replyAll(key, messageID: messageID) : .reply(key, messageID: messageID))
    }

    func downloadAttachments(of messageID: String) {
        guard let key = currentKey else { return }
        perform(.downloadAttachments(key, messageID: messageID))
    }

    func forward(_ messageID: String) {
        guard let key = currentKey else { return }
        perform(.forward(key, messageID: messageID))
    }

    func toggleStar(_ messageID: String) {
        guard let key = currentKey, case var .loaded(content) = phase,
              let index = content.messages.firstIndex(where: { $0.id == messageID }) else { return }
        content.messages[index].isStarred.toggle()
        phase = .loaded(content)
        remember(content)
        perform(.setStarred(key, messageID: messageID, starred: content.messages[index].isStarred))
    }

    func unsnooze() {
        guard let key = currentKey, case var .loaded(content) = phase else { return }
        content.snoozedUntil = nil
        phase = .loaded(content)
        remember(content)
        perform(.unsnooze(key))
    }

    // MARK: Reply box

    func applySuggestion(_ text: String) {
        replyText = text
        isReplyFocused = true
    }

    func sendReply() {
        guard let key = currentKey, let from = fromAccount ?? currentKey?.accountID,
              !replyText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty, progress != .sending else { return }
        progress = .sending
        perform(.sendReply(key, text: replyText, fromAccount: from))
    }

    /// The host reports how sending ended: success clears the box, failure keeps the text and shows the error.
    func replyDidFinish(success: Bool) {
        if success {
            replyText = ""
            progress = .editing
            isReplyFocused = false
        } else {
            progress = .failed
        }
    }

    func popOutReply() {
        guard let key = currentKey else { return }
        perform(.popOutReply(key, text: replyText))
    }

    // MARK: Zoom and find

    func zoomIn() { userZoom = min(userZoom + 0.1, 2) }
    func zoomOut() { userZoom = max(userZoom - 0.1, 0.6) }
    func resetZoom() { userZoom = 1 }

    func bodyController(for id: String) -> MessageWebController {
        if let existing = bodies[id] { return existing }
        let controller = MessageWebControllerPool.shared.take()
        bodies[id] = controller
        return controller
    }

    /// The body's view went away: its web view goes back to the pool for the next message.
    func releaseBody(for id: String) {
        if let controller = bodies.removeValue(forKey: id) ?? retiring.removeValue(forKey: id) {
            MessageWebControllerPool.shared.give(controller)
        }
    }

    func toggleFind() {
        isFinding.toggle()
        if !isFinding { findText = ""; findMiss = false }
    }

    /// Finds the next match in the open messages, in order, starting at the one that matched last.
    func findNext(backwards: Bool = false) async {
        guard let content, !findText.isEmpty else { return }
        let ids = content.messages.map(\.id).filter { bodies[$0] != nil }
        guard !ids.isEmpty else { return }
        let count = ids.count
        let start = min(findCursor, count - 1)
        for step in 0..<count {
            let offset = backwards ? count - step : step
            let position = (start + offset) % count
            guard let controller = bodies[ids[position]] else { continue }
            if await controller.find(findText, backwards: backwards, wraps: false) {
                findCursor = position
                findMiss = false
                return
            }
        }
        // Nothing after the cursor: start over from the first message.
        if findCursor != 0, let controller = bodies[ids[0]], await controller.find(findText, backwards: false, wraps: true) {
            findCursor = 0
            findMiss = false
            return
        }
        findMiss = true
    }
}
