import AppKit
import GNAppCore
import GNCore
import GNDesign
import SwiftUI

/// The live effects of the onboarding: connecting an account, notification permission and default mail app.
@MainActor
final class LiveOnboardingEffects: OnboardingEffects {
    private let main: MainWindowModel
    /// The connector of `AppServices` (`LiveAccountConnector(persist:)`): verifies the app password, stores it and starts the sync.
    private let connector: any AccountConnector

    init(main: MainWindowModel, connector: any AccountConnector) {
        self.main = main
        self.connector = connector
    }

    func connect(email: String, password: String) async throws -> OnboardingAccount {
        let account = try await connector.connect(email: email, password: password)
        let tint = main.colors.ensureTint(for: account.id.rawValue)
        return OnboardingAccount(email: account.email, initial: String(account.email.prefix(1)).uppercased(), tint: tint)
    }

    func openAppPasswordsPage() { NSWorkspace.shared.open(AppPasswordLinks.appPasswords) }

    func requestNotifications() async -> Bool { await SystemNotificationCenter().prepare() }

    func makeDefaultMailApp() async -> Bool {
        do {
            try await NSWorkspace.shared.setDefaultApplication(at: Bundle.main.bundleURL, toOpenURLsWithScheme: "mailto")
        } catch {
            return false
        }
        return DefaultMailReader.current().isGNative
    }
}

/// Opens the onboarding window (680×460, or 470×460 for the inbox step alone; no title bar) and closes it when the flow ends.
@MainActor
final class OnboardingController: NSObject, NSWindowDelegate {
    private var window: NSWindow?
    private var model: OnboardingModel?

    var isShowing: Bool { window != nil }

    func show(effects: any OnboardingEffects, mode: OnboardingModel.Mode = .firstRun, onFinish: @escaping (_ addedAccount: Bool) -> Void) {
        guard window == nil else { window?.makeKeyAndOrderFront(nil); NSApp.activate(); return }
        let model = OnboardingModel(effects: effects, mode: mode)
        model.onFinish = { [weak self] added in
            self?.close()
            onFinish(added)
        }
        let window = Self.makeWindow(content: OnboardingView(model: model), width: OnboardingView.width(for: mode))
        window.delegate = self
        self.model = model
        self.window = window
        window.center()
        window.makeKeyAndOrderFront(nil)
        NSApp.activate()
    }

    private func close() {
        let closing = window
        window = nil
        model = nil
        closing?.delegate = nil
        closing?.close()
    }

    func windowWillClose(_ notification: Notification) {
        let model = model
        window = nil
        self.model = nil
        model?.windowClosed()
    }

    static func makeWindow(content: some View, width: CGFloat = 680) -> NSWindow {
        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: width, height: 460), styleMask: [.titled, .closable, .fullSizeContentView],
            backing: .buffered, defer: false
        )
        window.isReleasedWhenClosed = false
        window.titleVisibility = .hidden
        window.titlebarAppearsTransparent = true
        window.isMovableByWindowBackground = true
        window.standardWindowButton(.miniaturizeButton)?.isHidden = true
        window.standardWindowButton(.zoomButton)?.isHidden = true
        window.identifier = NSUserInterfaceItemIdentifier("gn.onboarding")
        window.contentView = NSHostingView(rootView: content.ignoresSafeArea())
        return window
    }
}
