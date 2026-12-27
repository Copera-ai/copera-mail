import AppKit
import GNCore
import GNDesign
import Observation
import os
import SwiftUI

private let islandLog = Logger(subsystem: "ai.copera.mail", category: "CodeIsland")

/// Where the island sits and how big it is. Pure: the numbers come from the screen, so a test can feed it any layout.
struct CodeIslandGeometry: Equatable {
    enum Style: Equatable {
        /// Hugs the camera housing: the panel's top edge is the screen's top edge.
        case notch
        /// A Mac without a notch (or one that is not the main screen): a capsule under the menu bar.
        case pill
    }

    var style: Style
    /// The panel, in screen coordinates (origin at the bottom left).
    var panelFrame: CGRect
    /// What the shape starts as, before it grows: the notch itself, or a small capsule.
    var collapsedSize: CGSize
    /// How much of the panel is only there for the hover actions (a message's button row); 0 for a code.
    var actionsHeight: CGFloat = 0

    static let notchContentHeight: CGFloat = 70
    static let notchWidth: CGFloat = 380
    /// A new-message card: avatar and text, then the account and the buttons.
    static let mailContentHeight: CGFloat = 124
    /// The button row a message shows only while the pointer is on the island.
    static let mailActionsHeight: CGFloat = 48
    static let mailWidth: CGFloat = 430
    static let pillSize = CGSize(width: 360, height: 72)
    static let pillGap: CGFloat = 8

    /// `safeAreaTop`, `leftArea` and `rightArea` are `NSScreen.safeAreaInsets.top`, `auxiliaryTopLeftArea` and `auxiliaryTopRightArea`.
    static func make(
        screenFrame: CGRect, visibleFrame: CGRect, safeAreaTop: CGFloat, leftArea: CGRect?, rightArea: CGRect?, mail: Bool = false
    ) -> CodeIslandGeometry {
        if safeAreaTop > 0, let leftArea, let rightArea, rightArea.minX > leftArea.maxX {
            let housing = CGSize(width: rightArea.minX - leftArea.maxX, height: safeAreaTop)
            let size = CGSize(
                width: max(mail ? mailWidth : notchWidth, housing.width + 120), height: housing.height + (mail ? mailContentHeight : notchContentHeight)
            )
            let midX = (leftArea.maxX + rightArea.minX) / 2
            let frame = CGRect(x: midX - size.width / 2, y: screenFrame.maxY - size.height, width: size.width, height: size.height)
            return CodeIslandGeometry(style: .notch, panelFrame: frame, collapsedSize: housing, actionsHeight: mail ? mailActionsHeight : 0)
        }
        let pill = mail ? CGSize(width: mailWidth, height: mailContentHeight) : pillSize
        let frame = CGRect(x: screenFrame.midX - pill.width / 2, y: visibleFrame.maxY - pill.height - pillGap, width: pill.width, height: pill.height)
        return CodeIslandGeometry(
            style: .pill, panelFrame: frame, collapsedSize: CGSize(width: 150, height: 30), actionsHeight: mail ? mailActionsHeight : 0
        )
    }

    /// The notch lives on the screen that carries the menu bar.
    @MainActor
    static func current(forcePill: Bool = false, mail: Bool = false) -> CodeIslandGeometry? {
        guard let screen = NSScreen.screens.first else { return nil }
        return make(
            screenFrame: screen.frame, visibleFrame: screen.visibleFrame, safeAreaTop: forcePill ? 0 : screen.safeAreaInsets.top,
            leftArea: forcePill ? nil : screen.auxiliaryTopLeftArea, rightArea: forcePill ? nil : screen.auxiliaryTopRightArea, mail: mail
        )
    }
}

/// Is the frontmost app covering a whole screen (full screen)? The notch is hidden then, so the island would sit on top of its content.
@MainActor
enum FullScreenProbe {
    static func frontmostAppIsFullScreen() -> Bool {
        guard let pid = NSWorkspace.shared.frontmostApplication?.processIdentifier,
              let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]]
        else { return false }
        let sizes = NSScreen.screens.map(\.frame.size)
        return windows.contains { info in
            guard (info[kCGWindowOwnerPID as String] as? Int32) == pid, (info[kCGWindowLayer as String] as? Int) == 0,
                  let boundsInfo = info[kCGWindowBounds as String] as? NSDictionary,
                  let bounds = CGRect(dictionaryRepresentation: boundsInfo as CFDictionary)
            else { return false }
            // A normal window leaves room for the menu bar; one as tall as the screen is a full-screen space.
            return sizes.contains { bounds.width >= $0.width && bounds.height >= $0.height }
        }
    }
}

/// What a message's buttons do; the app wires them to the same paths as the system notification's actions.
struct MailActions {
    var banner: @MainActor () -> Void
    var reply: @MainActor () -> Void
}

/// What the island view shows and what the buttons do. Owned by the controller.
@MainActor
@Observable
final class CodeIslandModel {
    var content = CodeIslandModel.placeholder
    var geometry = CodeIslandGeometry(style: .pill, panelFrame: .zero, collapsedSize: .zero)
    /// The shape has grown to its full size.
    var expanded = false
    /// Copy was pressed: the button says "Copied".
    var copied = false
    /// Codes waiting behind this one.
    var queued = 0
    /// Messages that replaced the one on screen ("+2").
    var extra = 0
    /// The pointer is on the island: a message shows its actions.
    var actionsShown = false
    /// The Banner Action ran: the card says so ("Archived").
    var confirmation: String?
    @ObservationIgnored var onBanner: () -> Void = {}
    @ObservationIgnored var onReply: () -> Void = {}
    @ObservationIgnored var onClose: () -> Void = {}
    /// Reduce Motion: the shape fades instead of growing.
    var reduceMotion = false
    @ObservationIgnored var onPrimary: () -> Void = {}
    var isMail: Bool {
        if case .mail = content.kind { return true }
        return false
    }
    @ObservationIgnored var onHover: (Bool) -> Void = { _ in }

    static let placeholder = HUDContent(kind: .code(""), source: "", tint: AccountPalette.entries[8].tint, symbol: "number")
}

/// The panel is non-activating, so showing it never takes the keyboard from the app underneath; it can still become key (a click on it)
/// to receive Esc.
final class CodeIslandPanel: NSPanel {
    var onCancel: () -> Void = {}

    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }

    override func cancelOperation(_ sender: Any?) { onCancel() }

    /// AppKit pushes a window out from under the menu bar; the island has to sit there, over the notch.
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }
}

/// The island: grows out of the notch (a capsule under the menu bar without one). It shows a login code with Copy or Open Link, or a
/// new message (sender, subject, snippet; a click opens its thread), for the time the user chose in Settings (`nil`: until dismissed).
/// Hovering pauses the timer; a click outside or Esc leaves. Several arrivals queue and each has its turn, codes before mail; an item that
/// stays until dismissed gives way to the next arrival.
@MainActor
final class CodeIslandController {
    struct Item {
        var content: HUDContent
        /// Copies the code or opens the link; for a message, opens its thread.
        var action: (@MainActor () -> Void)?
        /// A message's Banner Action and Reply (the island closes after either).
        var mail: MailActions?
        /// How long it stays; `nil` until the user dismisses it.
        var stay: Duration?
    }

    private static let copiedStay: Duration = .milliseconds(1400)

    private static let minimumLeft: Duration = .seconds(2)

    let model = CodeIslandModel()
    private var panel: CodeIslandPanel?
    private var queue: [Item] = []
    private var current: Item?
    private var timer: Task<Void, Never>?
    private var transition: Task<Void, Never>?
    private var remaining: Duration = .zero
    /// The current item has no timer (the user chose "Until dismissed"); Copy gives it a short one to say "Copied".
    private var untilDismissed = false
    private static func isMail(_ content: HUDContent) -> Bool {
        if case .mail = content.kind { return true }
        return false
    }
    private var timerStart: ContinuousClock.Instant?
    private var hovering = false
    private var graceTask: Task<Void, Never>?
    /// Follows the pointer for a message: SwiftUI's hover can miss an exit when the panel resizes under a parked pointer.
    private var hoverPoll: Task<Void, Never>?
    private var monitors: [Any] = []
    private let forcePill: Bool
    /// Screenshots: the panel stays until dismissed and can be captured.
    private let capturable: Bool

    var isShowing: Bool { current != nil }

    init(forcePill: Bool = false, capturable: Bool = false) {
        self.forcePill = forcePill
        self.capturable = capturable
    }

    /// Shows the code now, or after the ones already on screen. `stay` is how long it stays; `nil` until dismissed.
    func present(_ content: HUDContent, stay: Duration?, action: (@MainActor () -> Void)? = nil, mail: MailActions? = nil) {
        let item = Item(content: content, action: action, mail: mail, stay: stay)
        if let shown = current, Self.isMail(content), Self.isMail(shown.content), panel != nil {
            // The newest message replaces the one on screen; the card counts the ones it replaced.
            replaceCurrent(with: item)
        } else if current == nil {
            show(item)
        } else {
            // Codes are time-sensitive: they go ahead of the mail that waits, and behind the codes already waiting.
            if Self.isMail(content) {
                queue.append(item)
            } else {
                queue.insert(item, at: queue.firstIndex { Self.isMail($0.content) } ?? queue.endIndex)
            }
            model.queued = queue.count
            // Nothing would ever end the one on screen: it makes way for the arrival.
            if untilDismissed { dismiss() }
        }
    }

    private func replaceCurrent(with item: Item) {
        current = item
        untilDismissed = item.stay == nil
        remaining = item.stay ?? .zero
        model.extra += 1
        model.confirmation = nil
        model.content = item.content
        if !hovering { startTimer() }
    }

    func dismiss() {
        guard panel != nil else { return }
        timer?.cancel()
        removeMonitors()
        let leaving = panel
        panel = nil
        current = nil
        model.expanded = false
        model.copied = false
        model.confirmation = nil
        model.extra = 0
        model.actionsShown = false
        graceTask?.cancel()
        hoverPoll?.cancel()
        transition?.cancel()
        let closing: Duration = .milliseconds(model.reduceMotion ? 180 : 320)
        transition = Task { [weak self] in
            try? await Task.sleep(for: closing)
            leaving?.orderOut(nil)
            guard !Task.isCancelled else { return }
            self?.showNext()
        }
    }

    /// Clears everything at once (the screen layout changed, the app quits).
    func dismissAll() {
        queue.removeAll()
        model.queued = 0
        dismiss()
    }

    // MARK: Showing

    private func showNext() {
        guard current == nil, !queue.isEmpty else { return }
        let next = queue.removeFirst()
        model.queued = queue.count
        show(next)
    }

    private func show(_ item: Item) {
        guard let geometry = CodeIslandGeometry.current(forcePill: forcePill, mail: Self.isMail(item.content)) else {
            islandLog.error("No screen to show a login code on")
            return
        }
        current = item
        untilDismissed = item.stay == nil
        remaining = item.stay ?? .zero
        hovering = false
        model.content = item.content
        model.geometry = geometry
        model.copied = false
        model.expanded = false
        model.reduceMotion = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        model.onPrimary = { [weak self] in self?.primary() }
        model.onBanner = { [weak self] in self?.bannerPressed() }
        model.onReply = { [weak self] in self?.replyPressed() }
        model.onClose = { [weak self] in self?.dismiss() }
        model.confirmation = nil
        model.extra = 0
        model.onHover = { [weak self] inside in self?.setHovering(inside) }

        model.actionsShown = false
        // A message rests short; the view always lays out at full size, pinned to the top, and the panel grows over it on hover.
        let full = geometry.panelFrame
        var resting = full
        resting.size.height -= geometry.actionsHeight
        resting.origin.y += geometry.actionsHeight
        let host = NSHostingView(rootView: CodeIslandView(model: model))
        host.frame = CGRect(x: 0, y: resting.height - full.height, width: full.width, height: full.height)
        host.autoresizingMask = [.minYMargin]
        let container = NSView(frame: CGRect(origin: .zero, size: resting.size))
        container.wantsLayer = true
        container.layer?.masksToBounds = true
        container.addSubview(host)
        let panel = CodeIslandPanel(contentRect: resting, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.isReleasedWhenClosed = false
        panel.contentView = container
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = false
        // `isFloatingPanel` resets the level to .floating, so it comes first: the level below is what keeps the island above the menu bar.
        // Above the menu bar, so it can cover the notch area, and over full-screen spaces' own windows.
        panel.isFloatingPanel = true
        panel.level = .statusBar + 1
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient, .ignoresCycle]
        panel.hidesOnDeactivate = false
        // A code must never show in a screen recording or a screen share. Only a debug build started for screenshots lifts this.
        panel.sharingType = capturable ? .readOnly : .none
        // The notch is black hardware: that surface is dark in every theme. The pill follows the theme.
        panel.appearance = geometry.style == .notch ? NSAppearance(named: .darkAqua) : nil
        panel.onCancel = { [weak self] in self?.dismiss() }
        panel.setFrame(resting, display: false)
        panel.orderFrontRegardless()
        self.panel = panel
        installMonitors()
        startHoverPoll()
        transition?.cancel()
        transition = Task { [weak self] in
            // One turn of the run loop with the collapsed shape on screen, so the growth is animated.
            try? await Task.sleep(for: .milliseconds(16))
            guard !Task.isCancelled else { return }
            self?.model.expanded = true
            self?.startTimer()
        }
        islandLog.debug("Login code island shown, \(self.queue.count, privacy: .public) queued")
    }

    // MARK: Actions

    /// The Banner Action: it runs, the card confirms for a moment and leaves.
    private func bannerPressed() {
        guard let item = current, model.confirmation == nil else { return }
        item.mail?.banner()
        model.confirmation = item.content.mail?.confirmation ?? "Done"
        timer?.cancel()
        untilDismissed = false
        remaining = Self.copiedStay
        if !hovering { startTimer() }
    }

    private func replyPressed() {
        guard let item = current else { return }
        item.mail?.reply()
        dismiss()
    }

    private func primary() {
        guard let item = current else { return }
        item.action?()
        switch item.content.kind {
        case .code:
            model.copied = true
            timer?.cancel()
            untilDismissed = false
            remaining = Self.copiedStay
            if !hovering { startTimer() }
        case .link, .notice, .mail:
            dismiss()
        }
    }

    // MARK: Timer

    private func startTimer() {
        timer?.cancel()
        guard !capturable, !untilDismissed else { return }
        timerStart = .now
        let wait = remaining
        timer = Task { [weak self] in
            try? await Task.sleep(for: wait)
            guard !Task.isCancelled else { return }
            self?.dismiss()
        }
    }

    private func setHovering(_ inside: Bool) {
        guard current != nil, hovering != inside else { return }
        hovering = inside
        setActions(shown: inside)
        if inside {
            timer?.cancel()
            if let timerStart { remaining = max(Self.minimumLeft, remaining - (ContinuousClock.now - timerStart)) }
        } else {
            startTimer()
        }
    }

    /// A message's actions follow the pointer: the panel grows first, the card then reveals them; on leaving they hide at once and the panel
    /// shrinks back when that animation is over (the area below the card never catches clicks).
    private func setActions(shown: Bool) {
        graceTask?.cancel()
        guard let item = current, Self.isMail(item.content), model.geometry.actionsHeight > 0 else { return }
        if shown {
            resizePanel(withActions: true)
            withAnimation(.easeOut(duration: 0.18)) { model.actionsShown = true }
        } else {
            // Leaving hides them at once; the panel follows when the animation is over.
            withAnimation(.easeInOut(duration: 0.18)) { model.actionsShown = false }
            graceTask = Task { [weak self] in
                try? await Task.sleep(for: .milliseconds(200))
                guard !Task.isCancelled, self?.model.confirmation == nil else { return }
                self?.resizePanel(withActions: false)
            }
        }
    }

    private func startHoverPoll() {
        hoverPoll?.cancel()
        guard let content = current?.content, Self.isMail(content) else { return }
        hoverPoll = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .milliseconds(80))
                self?.syncHover()
            }
        }
    }

    /// The card, buttons row included, is one hover area: the pointer is in it or it is not.
    private func syncHover() {
        guard current != nil, panel != nil else { return }
        let frame = model.geometry.panelFrame
        let height = frame.height - (model.actionsShown || model.confirmation != nil ? 0 : model.geometry.actionsHeight)
        let point = NSEvent.mouseLocation
        let inside = point.x >= frame.minX && point.x <= frame.maxX && point.y <= frame.maxY && point.y >= frame.maxY - height
        setHovering(inside)
    }

    private func resizePanel(withActions: Bool) {
        guard let panel else { return }
        let full = model.geometry.panelFrame
        let height = full.height - (withActions ? 0 : model.geometry.actionsHeight)
        panel.setFrame(CGRect(x: full.minX, y: full.maxY - height, width: full.width, height: height), display: true)
    }

    // MARK: Dismissing from outside

    private func installMonitors() {
        removeMonitors()
        let mouse: NSEvent.EventTypeMask = [.leftMouseDown, .rightMouseDown, .otherMouseDown]
        // A click in another app.
        if let global = NSEvent.addGlobalMonitorForEvents(matching: mouse, handler: { [weak self] _ in
            Task { @MainActor in self?.dismiss() }
        }) { monitors.append(global) }
        // A click in one of our windows, or Esc while the app is active.
        if let local = NSEvent.addLocalMonitorForEvents(matching: mouse.union(.keyDown), handler: { [weak self] event in
            MainActor.assumeIsolated {
                guard let self else { return }
                if event.type == .keyDown {
                    if event.keyCode == 53 { self.dismiss() }
                } else if event.window !== self.panel {
                    self.dismiss()
                }
            }
            return event
        }) { monitors.append(local) }
    }

    private func removeMonitors() {
        for monitor in monitors { NSEvent.removeMonitor(monitor) }
        monitors.removeAll()
    }
}

// MARK: View

struct CodeIslandView: View {
    let model: CodeIslandModel

    private var geometry: CodeIslandGeometry { model.geometry }
    private var size: CGSize { geometry.panelFrame.size }
    /// A message shows its short resting card until the pointer is on it (or the Banner Action ran).
    private var restingHeight: CGFloat {
        model.actionsShown || model.confirmation != nil ? size.height : size.height - geometry.actionsHeight
    }
    private var shapeSize: CGSize { model.expanded ? CGSize(width: size.width, height: restingHeight) : geometry.collapsedSize }

    private var animation: Animation {
        if model.reduceMotion { return .easeInOut(duration: 0.15) }
        return model.expanded ? .spring(response: 0.42, dampingFraction: 0.78) : .spring(response: 0.3, dampingFraction: 0.95)
    }

    var body: some View {
        ZStack(alignment: .top) {
            surface
            CodeIslandContent(model: model)
                // A message hangs from the notch (its card changes height); a code sits at the bottom of its panel.
                .padding(.top, model.isMail ? size.height - CodeIslandGeometry.mailContentHeight : 0)
                .frame(width: size.width, height: size.height, alignment: model.isMail ? .top : .bottom)
                .opacity(model.expanded ? 1 : 0)
                .animation(model.reduceMotion ? animation : .easeOut(duration: 0.2).delay(model.expanded ? 0.12 : 0), value: model.expanded)
        }
        .frame(width: model.reduceMotion ? size.width : shapeSize.width, height: model.reduceMotion ? size.height : shapeSize.height, alignment: .top)
        .opacity(model.reduceMotion ? (model.expanded ? 1 : 0) : 1)
        .clipShape(shape)
        .contentShape(shape)
        .onHover { model.onHover($0) }
        .overlay(alignment: .top) {
            if geometry.style == .pill { shape.strokeBorder(GNToken.border.color).frame(width: shapeSize.width, height: shapeSize.height) }
        }
        .frame(width: size.width, height: size.height, alignment: .top)
        .animation(animation, value: model.expanded)
        .animation(.easeInOut(duration: 0.18), value: model.actionsShown)
        .ignoresSafeArea()
    }

    private var shape: UnevenRoundedRectangle {
        switch geometry.style {
        case .notch: UnevenRoundedRectangle(bottomLeadingRadius: 26, bottomTrailingRadius: 26, style: .continuous)
        case .pill: UnevenRoundedRectangle(topLeadingRadius: 24, bottomLeadingRadius: 24, bottomTrailingRadius: 24, topTrailingRadius: 24, style: .continuous)
        }
    }

    @ViewBuilder
    private var surface: some View {
        switch geometry.style {
        // Pure black on purpose: it has to melt into the camera housing, which no theme colour does.
        case .notch: Color.black
        case .pill: GNToken.bgRaised.color
        }
    }
}

/// The row inside the island: account dot and sender, the code, the button.
struct CodeIslandContent: View {
    let model: CodeIslandModel

    var body: some View {
        if model.isMail {
            MailIslandCard(
                content: model.content, extra: model.extra, confirmation: model.confirmation, showsActions: model.actionsShown,
                gap: model.geometry.style == .notch ? .black : GNToken.bgRaised.color,
                onOpen: model.onPrimary, onBanner: model.onBanner, onReply: model.onReply, onClose: model.onClose
            )
        } else {
            codeRow
        }
    }

    private var codeRow: some View {
        HStack(spacing: 14) {
            VStack(alignment: .leading, spacing: model.isMail ? 2 : 3) {
                HStack(spacing: 6) {
                    Circle().fill(model.content.tint.color).frame(width: 9, height: 9).accessibilityHidden(true)
                    Text(model.content.source).font(GNFont.hint).foregroundStyle(GNToken.text2.color).lineLimit(1)
                    if model.queued > 0 {
                        Text("+\(model.queued)").font(GNFont.counter).foregroundStyle(GNToken.text3.color)
                            .accessibilityLabel("\(model.queued) more waiting")
                    }
                }
                switch model.content.kind {
                case let .code(code):
                    Text(code).font(.system(size: 28, weight: .semibold, design: .monospaced)).foregroundStyle(GNToken.text.color)
                        .lineLimit(1).minimumScaleFactor(0.6)
                case .link, .notice:
                    Text("Sign-in link").font(.system(size: 20, weight: .semibold)).foregroundStyle(GNToken.text.color)
                case let .mail(subject, snippet):
                    Text(subject).font(GNFont.title).foregroundStyle(GNToken.text.color).lineLimit(1)
                    Text(snippet).font(GNFont.control).foregroundStyle(GNToken.text2.color).lineLimit(1)
                }
            }
            Spacer(minLength: 8)
            if !model.isMail {
                Button(action: model.onPrimary) { label }
                    .buttonStyle(GNPrimaryButtonStyle())
                    .accessibilityLabel(accessibilityLabel)
            }
        }
        .padding(.horizontal, 20)
        .frame(height: min(model.geometry.panelFrame.height, CodeIslandGeometry.notchContentHeight))
        // A message island opens its thread with a click anywhere on it.
        .contentShape(Rectangle())
        .onTapGesture { if model.isMail { model.onPrimary() } }
        .accessibilityElement(children: model.isMail ? .combine : .contain)
        .accessibilityAddTraits(model.isMail ? .isButton : [])
        .accessibilityHint(model.isMail ? "Opens the conversation" : "")
    }

    @ViewBuilder
    private var label: some View {
        switch model.content.kind {
        case .code:
            if model.copied { Label("Copied", systemImage: "checkmark") } else { Label("Copy", systemImage: "doc.on.doc") }
        case .link, .notice, .mail:
            Label("Open Link", systemImage: "arrow.up.right.square")
        }
    }

    private var accessibilityLabel: String {
        switch model.content.kind {
        case .code: model.copied ? "Copied" : "Copy code"
        case .link, .notice: "Open sign-in link"
        case .mail: "Open conversation"
        }
    }
}
