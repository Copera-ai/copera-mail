#if DEBUG
import AppKit
import GNAppCore
import GNCore
import GNDesign
import SwiftUI

/// Debug-only: with `GN_SYSTEM_CAPTURE_DIR` set (and `GN_FIXTURES=1`), renders the six onboarding steps, the menu bar item's menu and the
/// code HUD, dark and light, with fictional data, into that directory and quits. Used for docs/evidence/SW-53.
@MainActor
enum SystemCapture {
    /// An onboarding whose connection waits until the capture lets it finish (or fails on demand).
    @MainActor
    private final class FakeEffects: OnboardingEffects {
        private var pending: CheckedContinuation<Void, any Error>?
        var failure: AccountConnectorError?

        func connect(email: String, password: String) async throws -> OnboardingAccount {
            if let failure { throw failure }
            try await withCheckedThrowingContinuation { pending = $0 }
            let index = email.hasPrefix("lia") ? 0 : 3
            return OnboardingAccount(email: email, initial: String(email.prefix(1)).uppercased(), tint: AccountPalette.entries[index].tint)
        }

        func finishConnect() {
            pending?.resume()
            pending = nil
        }

        func openAppPasswordsPage() {}
        func requestNotifications() async -> Bool { true }
        func makeDefaultMailApp() async -> Bool { true }
    }

    static func runIfRequested() {
        guard let directory = ProcessInfo.processInfo.environment["GN_SYSTEM_CAPTURE_DIR"] else { return }
        Task { @MainActor in
            try? FileManager.default.createDirectory(atPath: directory, withIntermediateDirectories: true)
            for dark in [true, false] {
                await onboarding(dark: dark, directory: directory)
                await menuBar(dark: dark, directory: directory)
                await hud(dark: dark, directory: directory)
                await hudPlacement(dark: dark, directory: directory)
            }
            NSApp.terminate(nil)
        }
    }

    /// With `GN_SYSTEM_MENU_DUMP=<file>`: after two seconds writes the titles of the menu bar (and the items of Go) to the file and quits.
    static func dumpMenusIfRequested() {
        guard let path = ProcessInfo.processInfo.environment["GN_SYSTEM_MENU_DUMP"] else { return }
        Task { @MainActor in
            try? await Task.sleep(for: .seconds(3))
            let menus = NSApp.mainMenu?.items ?? []
            var lines = ["menus: " + menus.map(\.title).joined(separator: " | ")]
            for title in ["Go", "Message", "File", "Edit"] {
                guard let menu = menus.first(where: { $0.title == title })?.submenu else { continue }
                lines.append("\(title): " + menu.items.map { item in
                    guard !item.isSeparatorItem else { return "-" }
                    let state = item.isEnabled ? "on" : "off"
                    return "\(item.title)[\(state) key=\(item.keyEquivalent.unicodeScalars.map(\.value)) mods=\(item.keyEquivalentModifierMask.rawValue)]"
                }.joined(separator: ", "))
            }
            try? lines.joined(separator: "\n").write(toFile: path, atomically: true, encoding: .utf8)
            NSApp.terminate(nil)
        }
    }

    private static func settle() async { try? await Task.sleep(for: .milliseconds(450)) }

    private static func onboarding(dark: Bool, directory: String) async {
        let effects = FakeEffects()
        let model = OnboardingModel(effects: effects)
        let window = OnboardingController.makeWindow(content: OnboardingView(model: model))
        window.appearance = NSAppearance(named: dark ? .darkAqua : .aqua)
        window.orderFrontRegardless()
        func shot(_ name: String) async {
            await settle()
            snapshot(window, name: name, dark: dark, directory: directory)
        }
        await shot("40-onboarding-1-welcome")
        model.start()
        model.email = "lia.duarte@gmail.example"
        await shot("41-onboarding-2-email")
        model.continueWithEmail()
        model.password = "abcd efgh ijkl mnop"
        await shot("42-onboarding-3-password")
        model.connect()
        await shot("43-onboarding-4-connecting")
        effects.finishConnect()
        await shot("44-onboarding-5-connected")
        model.addAnother()
        model.email = "ops@studio-nodo.example"
        await shot("45-onboarding-6-second-email-workspace")
        model.continueWithEmail()
        model.password = "wxyz wxyz wxyz wxyz"
        effects.failure = .wrongPassword
        model.connect()
        await shot("46-onboarding-7-wrong-password")
        effects.failure = nil
        model.connect()
        await settle()
        effects.finishConnect()
        await shot("47-onboarding-8-connected-two")
        model.finishInboxes()
        await shot("48-onboarding-9-notifications")
        model.allowNotifications()
        await shot("49-onboarding-10-default-mail-app")
        model.makeDefault()
        await shot("50-onboarding-11-all-set")
        window.close()
        // The rail's + and the No Accounts screen open the inbox step alone.
        let addModel = OnboardingModel(effects: FakeEffects(), mode: .addInbox)
        let addWindow = OnboardingController.makeWindow(content: OnboardingView(model: addModel), width: OnboardingView.width(for: .addInbox))
        addWindow.appearance = NSAppearance(named: dark ? .darkAqua : .aqua)
        addWindow.orderFrontRegardless()
        await settle()
        snapshot(addWindow, name: "53-add-inbox-email", dark: dark, directory: directory)
        addWindow.close()
        await render(AppPasswordStepsSheet {}, size: NSSize(width: 456, height: 400), name: "51-onboarding-step-by-step", dark: dark, directory: directory)
        await render(
            AppPasswordUpdateForm(
                email: "lia.duarte@gmail.example", password: "abcd efgh ijkl mnop", problem: AccountConnectorError.wrongPassword.onboardingMessage
            ) { _ in }
                .padding(24).background(GNToken.bgSurface.color),
            size: NSSize(width: 560, height: 260), name: "52-account-update-app-password", dark: dark, directory: directory
        )
    }

    private static func menuBar(dark: Bool, directory: String) async {
        let main = MainWindowModel.fixture()
        await main.loadAll()
        let integration = SystemIntegration(main: main, composer: ComposerHub(main: main))
        integration.preload(codes: [
            LoginCodeArrival(
                accountID: main.accounts.first { $0.name == "Nodo" }?.id ?? AccountID("fixture-nodo"), threadID: "t1", messageID: "m1", sender: "GitHub",
                kind: .code("482913"), receivedAt: Date().addingTimeInterval(-120)
            ),
            LoginCodeArrival(
                accountID: AccountID("fixture-nodo"), threadID: "t2", messageID: "m2", sender: "Notion",
                kind: .link(URL(fileURLWithPath: "/")), receivedAt: Date().addingTimeInterval(-300)
            ),
        ])
        let view = MenuBarContent(integration: integration) { _ in }.frame(width: 252).fixedSize().padding(24).background(GNToken.bgSurface.color)
        await render(view, size: NSSize(width: 300, height: 400), name: "67-menu-bar-menu", dark: dark, directory: directory)
    }

    private static func hud(dark: Bool, directory: String) async {
        let tint = AccountPalette.entries[8].tint
        let view = VStack(spacing: 6) {
            CodeHUDView(content: HUDContent(kind: .code("482 913"), source: "GitHub, to Nodo", tint: tint, symbol: "arrow.triangle.branch"))
            CodeHUDView(content: HUDContent(kind: .link(URL(fileURLWithPath: "/")), source: "Notion, to Nodo", tint: tint, symbol: "doc.text"))
            CodeHUDView(content: HUDContent(
                kind: .notice(title: "Sent late", text: "A scheduled message went out later than planned because your Mac was off or asleep."),
                source: "", tint: tint, symbol: "clock"
            ))
        }
        .padding(20).background(GNToken.bgSurface.color)
        await render(view, size: NSSize(width: 412, height: 330), name: "67-code-hud", dark: dark, directory: directory)
    }

    /// A mock 1440 x 900 screen (menu bar on top, Dock at the bottom) with the pop-up where `CodeHUDPlacement` puts it by default.
    private static func hudPlacement(dark: Bool, directory: String) async {
        let screen = CGSize(width: 1440, height: 900)
        let visible = CGRect(x: 0, y: 70, width: 1440, height: 805)
        let hud = CodeHUDView(content: HUDContent(
            kind: .code("482 913"), source: "GitHub, to Nodo", tint: AccountPalette.entries[8].tint, symbol: "arrow.triangle.branch"
        ))
        let size = NSHostingView(rootView: hud).fittingSize
        let origin = CodeHUDPlacement.origin(visibleFrame: visible, size: size, position: .bottomCenter, offset: CodeHUDPlacement.defaultOffset)
        let view = ZStack(alignment: .topLeading) {
            GNToken.bgSurface.color
            VStack(spacing: 0) {
                Rectangle().fill(GNToken.bgRail.color).frame(height: 25)
                Spacer()
                Capsule().fill(GNToken.bgRaised.color).frame(width: 520, height: 54).padding(.bottom, 8)
            }
            hud.offset(x: origin.x, y: screen.height - origin.y - size.height)
        }
        await render(view, size: NSSize(width: screen.width, height: screen.height), name: "79-code-hud-bottom-center", dark: dark, directory: directory)
    }

    private static func render(_ view: some View, size: NSSize, name: String, dark: Bool, directory: String) async {
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: size), styleMask: [.borderless], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        window.appearance = NSAppearance(named: dark ? .darkAqua : .aqua)
        window.contentView = NSHostingView(rootView: view.frame(width: size.width, height: size.height, alignment: .topLeading))
        window.orderFrontRegardless()
        await settle()
        snapshot(window, name: name, dark: dark, directory: directory)
        window.close()
    }

    private static func snapshot(_ window: NSWindow, name: String, dark: Bool, directory: String) {
        guard let frame = window.contentView, let rep = frame.bitmapImageRepForCachingDisplay(in: frame.bounds) else { return }
        frame.cacheDisplay(in: frame.bounds, to: rep)
        guard let data = rep.representation(using: .png, properties: [:]) else { return }
        try? data.write(to: URL(fileURLWithPath: directory).appendingPathComponent("\(name)-\(dark ? "dark" : "light").png"))
    }
}
#endif
