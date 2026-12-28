import GNCore
import GNDesign
import GNWeb
import SwiftUI
import WebKit

/// Hosts the `WKWebView` of a `MessageWebController`.
private struct WebViewHost: NSViewRepresentable {
    let webView: WKWebView

    func makeNSView(context: Context) -> WKWebView { webView }
    func updateNSView(_ nsView: WKWebView, context: Context) {}
}

/// The body of one open message: an isolated web view whose height follows its content, plus the banner for blocked
/// remote images and trackers. Plain-text messages go through the same document.
struct MessageBodyView: View {
    let model: ConversationViewModel
    let message: ConversationMessage
    let index: Int

    @Environment(\.colorScheme) private var scheme
    @State private var height: CGFloat
    @State private var report = RemoteContentReport()

    init(model: ConversationViewModel, message: ConversationMessage, index: Int) {
        self.model = model
        self.message = message
        self.index = index
        _height = State(initialValue: model.knownHeight(message.id) ?? 24)
    }

    /// What a new document depends on.
    private struct LoadKey: Hashable {
        var id: String
        var remote: RemoteContent
        var dark: Bool
        var darkMode: MessageDarkMode
        var quote: Bool
        /// The body arrived (or changed) after the message was first shown: the document is built again.
        var bodyLength: Int
    }

    private var loadKey: LoadKey {
        LoadKey(
            id: message.id, remote: model.remoteContent(for: message.id), dark: scheme == .dark, darkMode: model.darkMode(for: message.id),
            quote: model.quoteOpen.contains(message.id), bodyLength: (message.html?.utf8.count ?? -1) + message.plainText.utf8.count
        )
    }

    private var imagesLoaded: Bool { model.remoteContent(for: message.id) == .imagesAllowed }

    /// Only when something was held back: remote images (Spam, or the user prevents them) or trackers, if the tracker count is on.
    private var showsBanner: Bool {
        (report.hasBlockedImages && !imagesLoaded) || (!report.blockedTrackers.isEmpty && model.readingPreferences().showTrackerCount)
    }

    private var controller: MessageWebController { model.bodyController(for: message.id) }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            if showsBanner { RemoteContentBanner(
                report: report, imagesLoaded: imagesLoaded, showTrackerCount: model.readingPreferences().showTrackerCount
            ) {
                model.loadImages(for: message.id)
            } }
            WebViewHost(webView: controller.webView)
                .frame(height: max(height * model.zoom, 1))
        }
        .task(id: loadKey) { await load(loadKey) }
        .onAppear {
            controller.onHeight = { [model] in
                height = max($0, 1)
                model.rememberHeight(height, for: message.id)
                model.bodyDidReport()
            }
            controller.onMailto = { address in
                model.perform(.composeTo(address))
            }
        }
        .onDisappear { model.releaseBody(for: message.id) }
        .onChange(of: model.zoom, initial: true) { _, zoom in controller.pageZoom = zoom }
    }

    private var appearance: MessageAppearance { MessageDocumentRecipe.appearance(scheme: scheme, darkMode: model.darkMode(for: message.id)) }

    private func load(_ key: LoadKey) async {
        let html = key.quote ? message.html.map { $0 + (message.quotedHTML ?? "") } : message.html
        let text = key.quote ? message.plainText + (message.quotedText ?? "") : message.plainText
        let preparing = ReaderTrace.begin(.prepare, tag: GNLog.tag(message.id))
        let inlineIDs = Set(message.inline.keys)
        let appearance = appearance
        let index = index
        let preventTracking = model.readingPreferences().preventTracking
        // The sanitising runs off the main actor and is cached, so opening the message again costs nothing (and a neighbour the
        // reader prebuilt while idle is already there: see `MessageDocumentRecipe`).
        let source = MessageDocumentRecipe.Source(
            messageID: message.id, html: html, text: text, inlineIDs: inlineIDs, index: index, quote: key.quote
        )
        let document = await MessageDocumentRecipe.document(source, preventTracking: preventTracking, appearance: appearance, priority: .userInitiated)
        ReaderTrace.end(preparing)
        guard !Task.isCancelled else { return }
        report = document.report
        model.setPaper(document.usesPaper, for: message.id)
        await controller.load(ServedMessage(generation: 1, index: index, document: document, inline: message.inline, remote: key.remote))
    }
}

/// The one recipe of a message document, used by the open of a message and by the neighbour prebuild, so both compute the same
/// cache key and the prebuilt document is the one the open then finds.
@MainActor
enum MessageDocumentRecipe {
    static func appearance(scheme: ColorScheme, darkMode: MessageDarkMode) -> MessageAppearance {
        MessageAppearance(
            isDark: scheme == .dark,
            darkMode: darkMode,
            backgroundHex: GNToken.bgSurface.hex(for: scheme),
            textHex: GNToken.text.hex(for: scheme),
            secondaryTextHex: GNToken.text2.hex(for: scheme),
            linkHex: GNToken.accN.hex(for: scheme),
            ruleHex: GNToken.border.hex(for: scheme),
            codeBackgroundHex: GNToken.bgInset.hex(for: scheme)
        )
    }

    /// What a document is built from.
    struct Source: Sendable {
        var messageID: String
        var html: String?
        var text: String
        var inlineIDs: Set<String>
        var index: Int
        var quote: Bool
    }

    static func cacheKey(_ source: Source, preventTracking: Bool, appearance: MessageAppearance) -> MessageDocumentCache.Key {
        MessageDocumentCache.Key(
            messageID: source.messageID, index: source.index, htmlLength: source.html?.utf8.count ?? -1, textLength: source.text.utf8.count,
            quote: source.quote, preventTracking: preventTracking, inlineContentIDs: source.inlineIDs, appearance: appearance
        )
    }

    static func document(
        _ source: Source, preventTracking: Bool, appearance: MessageAppearance, priority: TaskPriority
    ) async -> MessageDocument {
        let key = cacheKey(source, preventTracking: preventTracking, appearance: appearance)
        return await MessageDocumentCache.shared.document(for: key, priority: priority) {
            MessageDocument.build(
                html: source.html, plainText: source.text, inlineContentIDs: source.inlineIDs, generation: 1, index: source.index,
                appearance: appearance, preventTracking: preventTracking
            )
        }
    }
}

/// "Remote images blocked" banner with the trackers that were stopped.
struct RemoteContentBanner: View {
    let report: RemoteContentReport
    let imagesLoaded: Bool
    var showTrackerCount = true
    let onLoad: () -> Void
    @State private var showTrackers = false

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: "eye.slash").font(.system(size: 13)).foregroundStyle(GNToken.text3.color)
            VStack(alignment: .leading, spacing: 1) {
                if report.hasBlockedImages && !imagesLoaded {
                    Text("Remote images are blocked").font(GNFont.control).foregroundStyle(GNToken.text.color).lineLimit(1).fixedSize()
                } else {
                    Text("Tracking blocked").font(GNFont.control).foregroundStyle(GNToken.text.color)
                }
            }
            if !report.blockedTrackers.isEmpty && showTrackerCount {
                Button { showTrackers = true } label: {
                    Text("\(report.blockedTrackers.count) tracker\(report.blockedTrackers.count == 1 ? "" : "s") blocked")
                        .font(GNFont.hint)
                        .foregroundStyle(GNToken.text2.color)
                        .underline()
                }
                .buttonStyle(.plain)
                .popover(isPresented: $showTrackers, arrowEdge: .bottom) { trackerList }
            }
            Spacer(minLength: 8)
            if report.hasBlockedImages && !imagesLoaded {
                Button("Load images", action: onLoad).buttonStyle(GNSecondaryButtonStyle())
            }
        }
        .padding(.horizontal, 12)
        .frame(minHeight: 40)
        .background(GNToken.bgInset.color, in: RoundedRectangle(cornerRadius: GNRadius.row, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: GNRadius.row, style: .continuous).strokeBorder(GNToken.border.color))
    }

    private var trackerList: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text("Blocked trackers").font(GNFont.title).foregroundStyle(GNToken.text.color)
            ForEach(report.blockedTrackers, id: \.self) { host in
                Text(host).font(GNFont.mono).foregroundStyle(GNToken.text2.color)
            }
            Text("They never load, even with images on.").font(GNFont.hint).foregroundStyle(GNToken.text3.color)
        }
        .padding(14)
        .frame(minWidth: 240, alignment: .leading)
        .background(GNToken.bgRaised.color)
    }
}
