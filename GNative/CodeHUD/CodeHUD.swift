import AppKit
import GNAppCore
import GNCore
import GNDesign
import SwiftUI

/// What the HUD shows: a code, a sign-in link, a plain notice ("Sent late"), or a new message (the notch island only).
struct HUDContent: Equatable {
    enum Kind: Equatable {
        case code(String)
        case link(URL)
        case notice(title: String, text: String)
        /// A new message: `source` is the sender; the island shows the subject and the start of the text, one line each.
        case mail(subject: String, snippet: String)
    }

    var kind: Kind
    /// "GitHub, to Nodo".
    var source: String
    var tint: AccountTint
    var symbol: String
    /// The sender's logo from the avatar cache; the symbol shows when there is none.
    var logoURL: URL?
    /// Only for `.mail`: what the notch card adds to the sender, subject and snippet.
    var mail: MailCard?
}

/// The extra facts of a new-message card: the avatar initials, the account, the time and the Banner Action button.
struct MailCard: Equatable {
    var initials: String
    var accountName: String
    var timeText: String
    var bannerTitle: String
    var bannerSymbol: String
    /// Shown for a moment once the Banner Action ran ("Archived").
    var confirmation: String
}

extension BannerAction {
    var islandTitle: String { title }
    var islandSymbol: String { symbol }
    var islandConfirmation: String { confirmation }
    /// The id the system notification's action uses, so the island runs the same code path.
    var notificationAction: String {
        switch self {
        case .archive: NotificationAction.archive
        case .trash: NotificationAction.trash
        case .markRead: NotificationAction.markRead
        }
    }
}

extension HUDContent {
    /// The account the message is for, named on the card.
    func inAccount(_ name: String) -> HUDContent {
        var copy = self
        copy.mail?.accountName = name
        return copy
    }

    /// A new message for the island or its Settings preview.
    static func newMail(
        sender: String, subject: String, snippet: String, tint: AccountTint, action: BannerAction
    ) -> HUDContent {
        let words = sender.split(separator: " ").prefix(2).compactMap(\.first)
        let initials = words.isEmpty ? "?" : String(words).uppercased()
        return HUDContent(
            kind: .mail(subject: subject, snippet: snippet), source: sender, tint: tint, symbol: "envelope",
            mail: MailCard(
                initials: initials, accountName: "", timeText: "now", bannerTitle: action.islandTitle, bannerSymbol: action.islandSymbol,
                confirmation: action.islandConfirmation
            )
        )
    }
}

/// The sign-in HUD: a 360 pt card on the screen of the active window (bottom center by default, see `CodeHUDPosition`), over other
/// apps, without taking the focus. It leaves by itself after the time chosen in Settings, or when its close button is clicked.
@MainActor
final class CodeHUDController {
    private var panel: NSPanel?
    private var dismissTask: Task<Void, Never>?
    private var onAction: (@MainActor () -> Void)?

    static let width: CGFloat = 360

    /// Shows the card; a new one replaces the one on screen. `action` runs when the button is clicked (the card closes after it).
    func show(
        _ content: HUDContent, position: CodeHUDPosition = .bottomCenter, offset: Double = CodeHUDPlacement.defaultOffset,
        duration: Duration? = .seconds(9), action: (@MainActor () -> Void)? = nil
    ) {
        dismiss()
        onAction = action
        // With no time limit (`duration` is `nil`) the card shows a close button: it is the way to dismiss it.
        let view = CodeHUDView(content: content, onClose: duration == nil ? { [weak self] in self?.dismiss() } : nil) { [weak self] in
            self?.onAction?()
            self?.dismiss()
        }
        let host = NSHostingView(rootView: view)
        host.setFrameSize(NSSize(width: Self.width, height: host.fittingSize.height))
        let panel = NSPanel(
            contentRect: NSRect(origin: .zero, size: host.frame.size), styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false
        )
        panel.isReleasedWhenClosed = false
        panel.contentView = host
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = true
        panel.level = .statusBar
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient, .ignoresCycle]
        panel.hidesOnDeactivate = false
        panel.isFloatingPanel = true
        place(panel, position: position, offset: offset)
        panel.orderFrontRegardless()
        self.panel = panel
        if let duration { scheduleDismiss(after: duration) }
    }

    /// `visibleFrame` leaves out the menu bar and the Dock; the screen is the one of the window with the keyboard focus.
    private func place(_ panel: NSPanel, position: CodeHUDPosition, offset: Double) {
        guard let screen = NSApp.keyWindow?.screen ?? NSScreen.main else { return }
        panel.setFrameOrigin(CodeHUDPlacement.origin(visibleFrame: screen.visibleFrame, size: panel.frame.size, position: position, offset: offset))
    }

    private func scheduleDismiss(after duration: Duration) {
        dismissTask?.cancel()
        dismissTask = Task { [weak self] in
            try? await Task.sleep(for: duration)
            guard !Task.isCancelled else { return }
            self?.dismiss()
        }
    }

    /// Moves the card that is on screen (the settings preview follows the controls live) and keeps it there a little longer.
    func reposition(position: CodeHUDPosition, offset: Double, keepFor duration: Duration?) {
        guard let panel else { return }
        place(panel, position: position, offset: offset)
        if let duration { scheduleDismiss(after: duration) }
    }

    func dismiss() {
        dismissTask?.cancel()
        dismissTask = nil
        panel?.orderOut(nil)
        panel = nil
    }

    var isShowing: Bool { panel != nil }
}

struct CodeHUDView: View {
    let content: HUDContent
    /// Set when the card has no time limit: shows a close button.
    var onClose: (() -> Void)?
    var onAction: () -> Void = {}

    var body: some View {
        HStack(spacing: 14) {
            icon
                .frame(width: 40, height: 40)
                .overlay(Circle().strokeBorder(content.tint.color, lineWidth: 3))
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                switch content.kind {
                case let .code(code):
                    Text(content.source).font(GNFont.hint).foregroundStyle(GNToken.text2.color)
                    Text(code).font(.system(size: 22, weight: .semibold, design: .monospaced)).foregroundStyle(GNToken.text.color)
                case .link:
                    Text(content.source).font(GNFont.hint).foregroundStyle(GNToken.text2.color)
                    Text("Sign-in link").font(.system(size: 17, weight: .semibold)).foregroundStyle(GNToken.text.color)
                case let .mail(subject, snippet):
                    Text(content.source).font(GNFont.hint).foregroundStyle(GNToken.text2.color)
                    Text(subject).font(GNFont.title).foregroundStyle(GNToken.text.color).lineLimit(1)
                    Text(snippet).font(GNFont.control).foregroundStyle(GNToken.text2.color).lineLimit(1)
                case let .notice(title, text):
                    Text(title).font(GNFont.title).foregroundStyle(GNToken.text.color)
                    Text(text).font(GNFont.control).foregroundStyle(GNToken.text2.color).fixedSize(horizontal: false, vertical: true)
                }
            }
            Spacer(minLength: 8)
            if let button {
                Button(action: onAction) {
                    Label(button.title, systemImage: button.symbol).font(GNFont.control)
                }
                .buttonStyle(GNPrimaryButtonStyle())
            }
        }
        .padding(14)
        .frame(width: CodeHUDController.width)
        .background(GNToken.bgRaised.color, in: RoundedRectangle(cornerRadius: GNRadius.sheet, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: GNRadius.sheet, style: .continuous).strokeBorder(GNToken.border.color))
        .overlay(alignment: .topTrailing) {
            if let onClose {
                Button(action: onClose) {
                    Image(systemName: "xmark").font(.system(size: 9, weight: .bold)).foregroundStyle(GNToken.text3.color).frame(width: 20, height: 20)
                }
                .buttonStyle(.plain)
                .accessibilityLabel("Close")
                .padding(8)
            }
        }
        .padding(6)
        .accessibilityElement(children: .contain)
    }

    @ViewBuilder
    private var icon: some View {
        if let url = content.logoURL, let image = NSImage(contentsOf: url) {
            Image(nsImage: image).resizable().scaledToFit().padding(6).clipShape(Circle())
        } else {
            Image(systemName: content.symbol).font(.system(size: 16)).foregroundStyle(GNToken.text2.color)
        }
    }

    private var button: (title: String, symbol: String)? {
        switch content.kind {
        case .code: ("Copy Code", "doc.on.doc")
        case .link: ("Open Link", "arrow.up.right.square")
        case .notice, .mail: nil
        }
    }
}

#if DEBUG
#Preview("Code HUD · dark") {
    VStack(spacing: 10) {
        CodeHUDView(content: HUDContent(kind: .code("482 913"), source: "Forge, to Nodo", tint: AccountPalette.entries[8].tint, symbol: "number"))
        CodeHUDView(content: HUDContent(kind: .link(URL(fileURLWithPath: "/")), source: "Notes, to Nodo", tint: AccountPalette.entries[8].tint, symbol: "link"))
        CodeHUDView(content: HUDContent(
            kind: .notice(title: "Sent late", text: "A scheduled message went out later than planned because your Mac was off or asleep."),
            source: "", tint: AccountPalette.entries[8].tint, symbol: "clock"
        ))
    }
    .padding(20).background(GNToken.bgSurface.color).preferredColorScheme(.dark)
}
#endif
