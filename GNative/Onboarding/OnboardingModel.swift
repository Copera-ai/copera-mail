import AppKit
import Foundation
import GNAppCore
import GNCore
import GNDesign
import Observation

/// The account the connection added, as the steps show it.
struct OnboardingAccount: Equatable {
    var email: String
    var initial: String
    var tint: AccountTint
}

/// What the onboarding asks of the system. The live one is `LiveOnboardingEffects`; the capture and the tests use a fake.
@MainActor
protocol OnboardingEffects: AnyObject {
    /// Verifies the app password and adds the account. Throws `AccountConnectorError`, or `CancellationError` when cancelled.
    func connect(email: String, password: String) async throws -> OnboardingAccount
    /// Opens Google's App passwords page in the browser.
    func openAppPasswordsPage()
    /// Shows the system permission prompt; `true` when alerts are allowed.
    func requestNotifications() async -> Bool
    /// Asks macOS to make Copera Mail the `mailto:` handler (the system confirms with the user); returns whether it is now.
    func makeDefaultMailApp() async -> Bool
}

/// The pieces of the "Add your inboxes" step.
enum InboxEntry: Equatable {
    case email
    case password
    case connecting
    case connected
}

/// The words for each reason a connection can fail.
extension AccountConnectorError {
    var onboardingMessage: String {
        switch self {
        case .wrongPassword:
            "Google didn’t accept this app password. Check that you pasted the app password, not your Google password, or create a new one."
        case .imapDisabled:
            "IMAP is turned off for this account, or your Workspace admin doesn’t allow it. Ask your admin to turn IMAP on, then try again."
        case .network:
            "Couldn’t reach Google. Check your connection and try again."
        case .notReady:
            "The password works, but Copera Mail couldn’t add the account. Try again in a moment."
        case .other:
            "Something went wrong while connecting. Try again."
        }
    }
}

/// The view model of the onboarding window: the flow plus what each button does.
@MainActor
@Observable
final class OnboardingModel {
    /// What the window is for: the whole first-run flow, or only the inbox step (the rail's +, the menu, the No Accounts screen).
    enum Mode: Equatable {
        case firstRun
        case addInbox
    }

    let mode: Mode
    private(set) var flow = OnboardingFlow()
    private(set) var entry = InboxEntry.email
    /// Every inbox connected in this session, in order.
    private(set) var accounts: [OnboardingAccount] = []
    private(set) var problem: String?
    private(set) var notificationsAllowed: Bool?
    private(set) var isDefaultMailApp = false
    var email = ""
    var password = ""
    var showsStepByStep = false
    /// Called once, when the flow ends (any way out).
    @ObservationIgnored var onFinish: (_ addedAccount: Bool) -> Void = { _ in }
    @ObservationIgnored private let effects: any OnboardingEffects
    @ObservationIgnored private var connection: Task<Void, Never>?

    init(effects: any OnboardingEffects, mode: Mode = .firstRun) {
        self.effects = effects
        self.mode = mode
        if mode == .addInbox { flow.start() }
    }

    var step: OnboardingStep { flow.step }
    var isWaiting: Bool { flow.isConnecting }
    var account: OnboardingAccount? { accounts.last }

    var emailIsValid: Bool { AppPasswordInput.isPlausibleEmail(email) }
    var isWorkspace: Bool { AppPasswordInput.isWorkspace(email) }
    var passwordIsComplete: Bool { AppPasswordInput.isComplete(password) }

    func progress(of step: OnboardingStep) -> OnboardingFlow.Progress { flow.progress(of: step) }

    func start() { flow.start() }

    // MARK: Inboxes

    /// "Continue" on the address.
    func continueWithEmail() {
        guard entry == .email, emailIsValid else { return }
        problem = nil
        entry = .password
    }

    /// "Back" from the password to the address.
    func backToEmail() {
        guard entry == .password else { return }
        problem = nil
        entry = .email
    }

    func openAppPasswordsPage() { effects.openAppPasswordsPage() }

    /// "Connect": verifies the app password and adds the account.
    func connect() {
        guard entry == .password, passwordIsComplete, !flow.isConnecting else { return }
        problem = nil
        entry = .connecting
        flow.beginConnecting()
        let address = AppPasswordInput.normalizedEmail(email)
        let secret = AppPasswordInput.normalized(password)
        connection?.cancel()
        connection = Task { [weak self] in
            guard let self else { return }
            do {
                let added = try await effects.connect(email: address, password: secret)
                guard !Task.isCancelled, entry == .connecting else { return }
                accounts.removeAll { $0.email == added.email }
                accounts.append(added)
                password = ""
                entry = .connected
            } catch {
                guard !Task.isCancelled, entry == .connecting else { return }
                problem = ((error as? AccountConnectorError) ?? .other).onboardingMessage
                entry = .password
            }
            flow.cancelConnecting()
        }
    }

    /// "Cancel" while connecting.
    func cancelConnect() {
        connection?.cancel()
        flow.cancelConnecting()
        if entry == .connecting { entry = .password }
    }

    /// "Add another inbox" after a connection.
    func addAnother() {
        guard entry == .connected else { return }
        email = ""
        password = ""
        problem = nil
        entry = .email
    }

    /// "Continue" after a connection: on to the next step.
    func finishInboxes() {
        guard entry == .connected, let account else { return }
        if mode == .addInbox {
            // Nothing follows the inbox step here: the window closes and the new accounts are already syncing.
            flow.skip()
            finishIfNeeded()
            return
        }
        flow.accountAdded(email: account.email)
    }

    // MARK: Other steps

    func allowNotifications() {
        Task { [weak self] in
            guard let self else { return }
            notificationsAllowed = await effects.requestNotifications()
            flow.completeStep()
        }
    }

    func makeDefault() {
        Task { [weak self] in
            guard let self else { return }
            isDefaultMailApp = await effects.makeDefaultMailApp()
            flow.completeStep()
        }
    }

    /// "Not Now" on any step.
    func skip() {
        connection?.cancel()
        flow.skip()
        finishIfNeeded()
    }

    func openMailbox() {
        flow.finish()
        finishIfNeeded()
    }

    /// The window was closed: the flow is over.
    func windowClosed() {
        connection?.cancel()
        guard !flow.isFinished else { return }
        flow.skip()
        if !flow.isFinished { flow.finish() }
        finishIfNeeded()
    }

    private var notified = false

    private func finishIfNeeded() {
        guard flow.isFinished, !notified else { return }
        notified = true
        onFinish(!accounts.isEmpty)
    }
}
