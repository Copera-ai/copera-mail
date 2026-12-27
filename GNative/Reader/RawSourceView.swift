import AppKit
import GNCore
import GNDesign
import GNMime
import SwiftUI

/// Identifies the message of a Show Original window.
struct RawSourceID: Codable, Hashable {
    var accountID: String
    var messageID: String
    var subject: String

    init(key: ThreadKey, messageID: String, subject: String) {
        accountID = key.accountID.rawValue
        self.messageID = messageID
        self.subject = subject
    }
}

/// "Show Original": a summary of the message (ids, dates, SPF, DKIM, DMARC) over the source exactly as Gmail has it
/// (`messages.get` with `format=raw`), read-only, in a monospaced font. (The type keeps its old "RawSource" name.)
struct RawSourceView: View {
    static let windowID = "raw-source"
    let model: MainWindowModel
    let id: RawSourceID
    /// Debug captures and previews: shown instead of downloading.
    var previewText: String?
    @State private var phase: Phase = .loading

    /// A downloaded message: the exact bytes (for Download Original) and the same text to show and copy.
    private struct Original: Sendable {
        let data: Data
        let text: String
        let summary: OriginalSummary

        init(data: Data) {
            self.data = data
            text = String(bytes: data, encoding: .utf8) ?? String(bytes: data, encoding: .isoLatin1) ?? ""
            summary = OriginalSummary.parse(raw: data)
        }
    }

    private enum Phase {
        case loading
        case loaded(Original)
        case failed(String)
    }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 10) {
                Color.clear.frame(width: 70, height: 1)
                Text("Show Original").font(GNFont.title).foregroundStyle(GNToken.text.color).lineLimit(1)
                Spacer(minLength: 8)
                if case let .loaded(original) = phase {
                    Button("Download Original") { download(original) }.buttonStyle(GNSecondaryButtonStyle())
                    Button("Copy to clipboard") {
                        NSPasteboard.general.clearContents()
                        NSPasteboard.general.setString(original.text, forType: .string)
                    }
                    .buttonStyle(GNSecondaryButtonStyle())
                }
            }
            .padding(.horizontal, 16)
            .frame(height: 52)
            Rectangle().fill(GNToken.border.color).frame(height: 1)
            content
        }
        .frame(minWidth: 620, minHeight: 420)
        .background(GNToken.bgSurface.color)
        .ignoresSafeArea()
        .task { await load() }
    }

    @ViewBuilder
    private var content: some View {
        switch phase {
        case .loading:
            ProgressView().controlSize(.small).frame(maxWidth: .infinity, maxHeight: .infinity)
        case let .failed(text):
            Text(text).font(GNFont.body).foregroundStyle(GNToken.text2.color).frame(maxWidth: .infinity, maxHeight: .infinity)
        case let .loaded(original):
            VStack(spacing: 0) {
                SummaryTable(summary: original.summary)
                Rectangle().fill(GNToken.border.color).frame(height: 1)
                OriginalTextView(text: original.text)
            }
        }
    }

    private func download(_ original: Original) {
        let panel = NSSavePanel()
        let title = id.subject.isEmpty ? (original.summary.subject ?? "") : id.subject
        panel.nameFieldStringValue = Self.fileName(title)
        panel.allowedContentTypes = [.emailMessage]
        guard panel.runModal() == .OK, let url = panel.url else { return }
        try? original.data.write(to: url)
    }

    /// `<subject>.eml` without path separators or control characters.
    static func fileName(_ subject: String) -> String {
        let cleaned = subject.unicodeScalars.map { scalar -> Character in
            "/:\\".unicodeScalars.contains(scalar) || CharacterSet.controlCharacters.contains(scalar) ? " " : Character(scalar)
        }
        let base = String(cleaned).split(whereSeparator: { $0 == " " }).joined(separator: " ")
        return (base.isEmpty ? "message" : String(base.prefix(120))) + ".eml"
    }

    private func load() async {
        if let previewText {
            phase = .loaded(await Self.decode(Data(previewText.utf8)))
            return
        }
        guard let services = model.services else {
            phase = .failed("The original isn’t available with the sample data.")
            return
        }
        do {
            let data = try await services.rawMessage(account: AccountID(id.accountID), messageID: id.messageID)
            phase = .loaded(await Self.decode(data))
        } catch {
            phase = .failed("Couldn’t download the original message. Check your connection and try again.")
        }
    }

    /// Decoding a large message happens off the main thread.
    private static func decode(_ data: Data) async -> Original {
        await Task.detached(priority: .userInitiated) { Original(data: data) }.value
    }
}

// MARK: - Summary

private struct SummaryTable: View {
    let summary: OriginalSummary

    var body: some View {
        Grid(alignment: .topLeading, horizontalSpacing: 16, verticalSpacing: 7) {
            row("Message ID", summary.messageID)
            row("Created at", created)
            row("From", summary.from)
            row("To", summary.to)
            row("Subject", summary.subject)
            if let spf = summary.spf {
                GridRow {
                    label("SPF")
                    Self.verdictText(spf, detail: spf.ip.map { "with IP \($0)" } ?? spf.domain.map { "with domain \($0)" }, quoted: false)
                }
            }
            if let dkim = summary.dkim {
                GridRow {
                    label("DKIM")
                    Self.verdictText(dkim, detail: dkim.domain.map { "with domain \($0)" }, quoted: true)
                }
            }
            if let dmarc = summary.dmarc {
                GridRow {
                    label("DMARC")
                    Self.verdictText(dmarc, detail: nil, quoted: true)
                }
            }
        }
        .font(GNFont.hint)
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(GNToken.bgSide.color)
    }

    @ViewBuilder
    private func row(_ title: String, _ value: String?) -> some View {
        if let value {
            GridRow {
                label(title)
                Text(value).foregroundStyle(GNToken.text.color).textSelection(.enabled).frame(maxWidth: .infinity, alignment: .leading)
            }
        }
    }

    private func label(_ title: String) -> some View {
        Text(title).foregroundStyle(GNToken.text3.color).frame(width: 84, alignment: .leading)
    }

    private var created: String? {
        guard let date = summary.date else { return nil }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "MMM d, y, h:mm a"
        var text = formatter.string(from: Date(timeIntervalSince1970: TimeInterval(date.unix)))
        if let delay = summary.deliveredAfterSeconds { text += " (Delivered after \(Self.duration(delay)))" }
        return text
    }

    static func duration(_ seconds: Int) -> String {
        func unit(_ value: Int, _ name: String) -> String { "\(value) \(name)\(value == 1 ? "" : "s")" }
        if seconds < 60 { return unit(seconds, "second") }
        if seconds < 3_600 { return unit(seconds / 60, "minute") }
        if seconds < 86_400 { return unit(seconds / 3_600, "hour") }
        return unit(seconds / 86_400, "day")
    }

    private static func color(_ verdict: AuthVerdict) -> Color {
        if verdict.isPass { return GNToken.ok.color }
        if verdict.isFailure { return GNToken.danger.color }
        return GNToken.text2.color
    }

    private static func verdictText(_ verdict: AuthVerdict, detail: String?, quoted: Bool) -> some View {
        let word = quoted ? "'\(verdict.verdict)'" : verdict.verdict
        var head = AttributedString(word)
        head.font = GNFont.hint.weight(.semibold)
        head.foregroundColor = color(verdict)
        var tail = AttributedString(detail.map { " \($0)" } ?? "")
        tail.foregroundColor = GNToken.text.color
        return Text(head + tail)
            .textSelection(.enabled)
            .frame(maxWidth: .infinity, alignment: .leading)
    }
}

// MARK: - Source

/// The source in an `NSTextView`: lazy layout keeps a multi-megabyte message responsive; SwiftUI `Text` would lay out all of it.
private struct OriginalTextView: NSViewRepresentable {
    let text: String

    func makeNSView(context: Context) -> NSScrollView {
        let scroll = NSTextView.scrollableTextView()
        scroll.drawsBackground = false
        scroll.hasVerticalScroller = true
        guard let view = scroll.documentView as? NSTextView else { return scroll }
        view.isEditable = false
        view.isSelectable = true
        view.drawsBackground = false
        view.isRichText = false
        view.usesFindBar = true
        view.isIncrementalSearchingEnabled = true
        view.textContainerInset = NSSize(width: 12, height: 12)
        view.font = NSFont.monospacedSystemFont(ofSize: 11, weight: .regular)
        view.textColor = GNToken.text.nsColor
        view.string = text
        return scroll
    }

    func updateNSView(_ scroll: NSScrollView, context: Context) {
        guard let view = scroll.documentView as? NSTextView, view.string != text else { return }
        view.string = text
        view.textColor = GNToken.text.nsColor
    }
}
