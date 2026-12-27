#if DEBUG
import AppKit
import GNCore
import GNDesign
import GNWeb
import SwiftUI

/// Debug-only: with `GN_READER_CAPTURE_DIR` and `GN_READER_CAPTURE_ONLY=bench`, the app switches A, B, C, A, B, C, A between three
/// large fictional HTML conversations (CI-report-like tables with many blocked remote images) in a real window and writes the
/// per-stage timings of `ReaderTrace` to `bench.txt` in that directory, then quits. A second part opens four more conversations in a
/// row (J presses) without and with the neighbour prebuild. Fictional data only; used for docs/evidence/SW-100.
@MainActor
enum ReaderBench {
    private struct Provider: ConversationProviding {
        let contents: [String: ConversationContent]
        func localMessages(for key: ThreadKey, last count: Int) async -> [LocalMessage] {
            guard let messages = contents[key.threadID]?.messages else { return [] }
            return messages.enumerated().suffix(count).map { LocalMessage(index: $0.offset, message: $0.element) }
        }
        func conversation(for key: ThreadKey) async throws -> ConversationContent {
            guard let content = contents[key.threadID] else { throw URLError(.fileDoesNotExist) }
            return content
        }
    }

    /// A CI report: summary, a long table of fictional test results and many remote badge images (blocked by default).
    static func reportHTML(seed: Int, rows: Int = 1100, images: Int = 160) -> String {
        var html = "<div style=\"font-family:Arial,sans-serif;color:#24292f\"><h2 style=\"margin:0 0 8px\">Build \(seed) report</h2>"
        html += "<p>Fictional pipeline summary for the reader benchmark. Every address here is made up.</p>"
        for badge in 0..<images {
            html += "<img src=\"https://ci\(badge % 9).example.test/badge/\(seed)/\(badge).png\" width=\"120\" height=\"20\" alt=\"badge \(badge)\"> "
        }
        html += "<table width=\"100%\" cellpadding=\"6\" style=\"border-collapse:collapse;margin-top:12px\">"
        for row in 0..<rows {
            let color = row % 7 == 0 ? "#cf222e" : "#1a7f37"
            html += "<tr style=\"background:\(row % 2 == 0 ? "#f6f8fa" : "#ffffff")\">"
            html += "<td style=\"border:1px solid #d0d7de;font-size:13px\">suite/\(seed)/case-\(row)</td>"
            html += "<td style=\"border:1px solid #d0d7de;color:\(color);font-weight:600\">\(row % 7 == 0 ? "FAILED" : "passed")</td>"
            html += "<td style=\"border:1px solid #d0d7de\">\(row % 90).\(row % 10)s</td>"
            html += "<td style=\"border:1px solid #d0d7de\"><a href=\"https://ci.example.test/run/\(seed)/\(row)\">details</a></td></tr>"
        }
        html += "</table></div>"
        return html
    }

    private static func content(_ name: String, seed: Int) -> ConversationContent {
        let key = ThreadKey(accountID: FixtureDataSource.nodo, threadID: name)
        let sender = ConversationParticipant(name: "CI Reports", email: "ci@reports.example")
        let me = ConversationParticipant(name: "Lia Duarte", email: "lia@nodo.example", isMe: true)
        let date = FixtureData.date(daysAgo: 0, hour: 9, minute: 30)
        let messages = [
            ConversationMessage(id: "\(name)-1", sender: sender, to: [me], date: date, html: reportHTML(seed: seed)),
            ConversationMessage(
                id: "\(name)-2", sender: sender, to: [me], date: date.addingTimeInterval(600), html: reportHTML(seed: seed + 100, rows: 300, images: 40)
            ),
        ]
        return ConversationContent(key: key, subject: "CI report \(name)", accountName: "Nodo", messages: messages, meName: me.name, meEmail: me.email)
    }

    static func run(directory: String, dark: Bool) async {
        let names = ["bench-A", "bench-B", "bench-C"]
        let nav = ["nav-off-A", "nav-off-B", "nav-off-C", "nav-off-D", "nav-on-A", "nav-on-B", "nav-on-C", "nav-on-D"]
        var contents: [String: ConversationContent] = [:]
        for (index, name) in names.enumerated() { contents[name] = content(name, seed: index + 1) }
        for (index, name) in nav.enumerated() { contents[name] = content(name, seed: index + 10) }
        let size = reportHTML(seed: 1).utf8.count
        let model = ConversationViewModel(provider: Provider(contents: contents), calendar: FixtureDataSource.calendar, clock: { FixtureDataSource.now })
        let tint = AccountPalette.entries[0].tint
        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 760, height: 860), styleMask: [.titled, .fullSizeContentView], backing: .buffered, defer: false
        )
        window.isReleasedWhenClosed = false
        window.ignoresMouseEvents = true
        window.appearance = NSAppearance(named: dark ? .darkAqua : .aqua)
        window.contentView = NSHostingView(rootView: ConversationView(model: model, tint: tint, fromOptions: []).frame(width: 760, height: 860))
        window.orderFrontRegardless()
        try? await Task.sleep(for: .milliseconds(600))

        let scheme: ColorScheme = dark ? .dark : .light

        /// Selects one conversation the way the reader column does and returns the line for the table.
        func measure(_ step: String, _ name: String, kind: String, next: String? = nil) async -> String {
            let before = ReaderTrace.snapshot().count
            var blank = 0.0
            let start = ContinuousClock.now
            model.show(ThreadKey(accountID: FixtureDataSource.nodo, threadID: name))
            if let next { model.prebuildNeighbours([ThreadKey(accountID: FixtureDataSource.nodo, threadID: next)], scheme: scheme) }
            var visible = 0.0
            var last = start
            while true {
                try? await Task.sleep(for: .milliseconds(4))
                let tick = ContinuousClock.now
                let gap = tick - last
                last = tick
                let gapMs = Double(gap.components.seconds) * 1000 + Double(gap.components.attoseconds) / 1e15
                let now = tick - start
                let ms = Double(now.components.seconds) * 1000 + Double(now.components.attoseconds) / 1e15
                switch model.phase {
                case .loaded: break
                default: blank += gapMs
                }
                let fresh = ReaderTrace.snapshot().dropFirst(before)
                if let done = fresh.first(where: { $0.stage == .bodyVisible }) { visible = done.milliseconds; break }
                if ms > 8000 { visible = -1; break }
            }
            let fresh = ReaderTrace.snapshot().dropFirst(before)
            let selectMs = fresh.first(where: { $0.stage == .select })?.milliseconds ?? -1
            return String(format: "%@ %@ %@ select=%.0f blank~%.0f visible=%.0f", step, name, kind, selectMs, blank, visible)
        }

        ReaderTrace.startRecording()
        var lines = ["First message HTML: \(size / 1000) KB; two messages per conversation (second opens collapsed).", "step  select(ms) blank(ms) visible(ms)"]
        let order = ["bench-A", "bench-B", "bench-C", "bench-A", "bench-B", "bench-C", "bench-A"]
        var seen: Set<String> = []
        for (step, name) in order.enumerated() {
            lines.append(await measure("\(step)", name, kind: seen.insert(name).inserted ? "cold" : "warm"))
            // Let layout and the second message settle before the next click.
            try? await Task.sleep(for: .milliseconds(700))
        }
        // J / K: each conversation is opened for the first time, from the previous one. "off" is the plain open; "on" has the
        // reader prebuild the next conversation after the selection settled (the pause is the time a person takes to press J).
        lines.append("")
        lines.append("Next-row open (J), first time, without and with the neighbour prebuild:")
        for group in ["off", "on"] {
            let names = nav.filter { $0.hasPrefix("nav-\(group)-") }
            for (step, name) in names.enumerated() {
                let next = group == "on" && step + 1 < names.count ? names[step + 1] : nil
                lines.append(await measure("\(group)\(step)", name, kind: step == 0 ? "first" : "next", next: next))
                try? await Task.sleep(for: .milliseconds(1500))
            }
        }
        let records = ReaderTrace.stopRecording()
        lines.append("")
        lines.append("Stage totals over all steps (count, mean ms, max ms):")
        for stage in ReaderStage.allCases {
            let list = records.filter { $0.stage == stage }.map(\.milliseconds)
            guard !list.isEmpty else { continue }
            lines.append(String(format: "%@ n=%d mean=%.1f max=%.1f", stage.rawValue, list.count, list.reduce(0, +) / Double(list.count), list.max() ?? 0))
        }
        let schemeName = dark ? "dark" : "light"
        if let frameView = window.contentView?.superview, let rep = frameView.bitmapImageRepForCachingDisplay(in: frameView.bounds) {
            frameView.cacheDisplay(in: frameView.bounds, to: rep)
            try? rep.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: directory).appendingPathComponent("bench-\(schemeName).png"))
        }
        window.close()
        try? lines.joined(separator: "\n").write(toFile: directory + "/bench-\(schemeName).txt", atomically: true, encoding: .utf8)
    }
}
#endif
