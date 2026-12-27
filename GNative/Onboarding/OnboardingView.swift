import GNAppCore
import GNCore
import GNDesign
import SwiftUI

/// The first-run window, 680×460: the steps on the left, the current one on the right. In `.addInbox` mode only the inbox step shows,
/// in a narrower window (`OnboardingView.width(for:)`).
struct OnboardingView: View {
    let model: OnboardingModel

    static func width(for mode: OnboardingModel.Mode) -> CGFloat { mode == .firstRun ? 680 : 470 }

    var body: some View {
        HStack(spacing: 0) {
            if model.mode == .firstRun {
                StepList(model: model)
                    .frame(width: 210)
                    .frame(maxHeight: .infinity)
                    .background(GNToken.bgRail.color)
                Rectangle().fill(GNToken.border.color).frame(width: 1)
            }
            StepContent(model: model)
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                .background(GNToken.bgSurface.color)
        }
        .frame(width: Self.width(for: model.mode), height: 460)
        .animation(.easeOut(duration: 0.18), value: model.step)
        .animation(.easeOut(duration: 0.18), value: model.isWaiting)
    }
}

/// Filled circle for a finished step, ring for the current one, hollow for the next ones, on a line in the account colour.
private struct StepList: View {
    let model: OnboardingModel

    private var tint: Color { model.account?.tint.color ?? GNToken.accP.color }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            ForEach(OnboardingStep.allCases, id: \.self) { step in
                row(step)
            }
            Spacer()
        }
        .padding(.leading, 24)
        .padding(.top, 72)
        .accessibilityElement(children: .contain)
    }

    private func row(_ step: OnboardingStep) -> some View {
        let progress = model.progress(of: step)
        return HStack(spacing: 14) {
            ZStack {
                Circle().strokeBorder(progress == .done ? .clear : (progress == .current ? GNToken.text.color : GNToken.text3.color), lineWidth: 2)
                    .background(Circle().fill(progress == .done ? tint : .clear))
                    .frame(width: 18, height: 18)
                if progress == .done {
                    Image(systemName: "checkmark").font(.system(size: 9, weight: .bold)).foregroundStyle(GNToken.onAcc.color)
                }
            }
            .frame(width: 18)
            Text(step.onboardingTitle)
                .font(.system(size: 13, weight: progress == .current ? .semibold : .regular))
                .foregroundStyle(progress == .current ? GNToken.text.color : (progress == .done ? GNToken.text2.color : GNToken.text3.color))
        }
        .frame(height: 22)
        .padding(.bottom, 18)
        .background(alignment: .topLeading) {
            if step != .ready {
                Rectangle().fill(progress == .done ? tint : GNToken.border.color).frame(width: 2, height: 40).offset(x: 8, y: 20)
            }
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(step.onboardingTitle), \(progress == .done ? "done" : progress == .current ? "current step" : "next")")
    }
}

extension OnboardingStep {
    /// The name in the list on the left (the account step is about inboxes, not just Google).
    var onboardingTitle: String { self == .account ? "Inboxes" : title }
}

private struct StepContent: View {
    let model: OnboardingModel

    var body: some View {
        if model.step == .account {
            InboxStepContent(model: model)
        } else {
            generic
        }
    }

    private var generic: some View {
        VStack(alignment: .leading, spacing: 0) {
            art.frame(height: 100, alignment: .topLeading).padding(.bottom, 24)
            Text(title).font(.system(size: 28, weight: .semibold)).foregroundStyle(GNToken.text.color).padding(.bottom, 12)
            Text(text).font(.system(size: 14.5)).foregroundStyle(GNToken.text2.color)
                .lineSpacing(5).fixedSize(horizontal: false, vertical: true).frame(maxWidth: 380, alignment: .leading)
            if let chip { AccountChip(account: chip).padding(.top, 16) }
            HStack(spacing: 10) { buttons }.padding(.top, 28)
            Spacer(minLength: 0)
        }
        .padding(.leading, 44)
        .padding(.top, 52)
        .padding(.trailing, 32)
    }

    private var chip: OnboardingAccount? {
        [.notifications, .defaultMail, .ready].contains(model.step) ? model.account : nil
    }

    private var title: String {
        switch model.step {
        case .welcome: "Welcome to Copera Mail"
        case .account: "Add your inboxes"
        case .notifications: "Stay in the Loop"
        case .defaultMail: "Make Copera Mail Your Mail App"
        case .ready: "You’re All Set"
        }
    }

    private var text: String {
        switch model.step {
        case .welcome: "A fast, native Gmail client for your Mac."
        case .account: ""
        case .notifications:
            "Get a notification when new mail arrives, with quick actions to archive, mark as read or trash. You can change this anytime in Settings."
        case .defaultMail: "Open email links from your browser and other apps in Copera Mail. You can change this anytime in Settings, under General."
        case .ready: "Your mail is syncing. Your messages will show up in the window in a moment."
        }
    }

    @ViewBuilder
    private var art: some View {
        switch model.step {
        case .welcome:
            Image(nsImage: NSApp.applicationIconImage).resizable().frame(width: 88, height: 88)
        case .account: EmptyView()
        case .notifications: badged("bell")
        case .defaultMail: badged("link")
        case .ready: badged("checkmark", tint: GNToken.ok.color)
        }
    }

    private func badged(_ symbol: String, tint: Color? = nil) -> some View {
        let account = model.account
        return ZStack(alignment: .bottomTrailing) {
            AccountSpool(.account(account?.tint ?? AccountPalette.entries[0].tint, initial: account?.initial ?? ""))
                .scaleEffect(2.2).frame(width: 88, height: 88)
            Image(systemName: symbol).font(.system(size: 16, weight: .medium)).foregroundStyle(tint ?? GNToken.text.color)
                .frame(width: 34, height: 34).background(GNToken.bgRaised.color, in: Circle())
                .overlay(Circle().strokeBorder(GNToken.bgSurface.color, lineWidth: 3)).offset(x: 14, y: 4)
        }
        .accessibilityHidden(true)
    }

    @ViewBuilder
    private var buttons: some View {
        switch model.step {
        case .welcome:
            primary("Continue") { model.start() }
        case .account: EmptyView()
        case .notifications:
            secondary("Not Now") { model.skip() }
            primary("Allow Notifications") { model.allowNotifications() }
        case .defaultMail:
            secondary("Not Now") { model.skip() }
            primary("Make Default") { model.makeDefault() }
        case .ready:
            primary("Open Mailbox") { model.openMailbox() }
        }
    }

    private func primary(_ title: String, action: @escaping () -> Void) -> some View {
        Button(title, action: action).buttonStyle(GNPrimaryButtonStyle()).keyboardShortcut(.defaultAction)
    }

    private func secondary(_ title: String, action: @escaping () -> Void) -> some View {
        Button(title, action: action).buttonStyle(GNSecondaryButtonStyle())
    }
}

struct AccountChip: View {
    let account: OnboardingAccount

    var body: some View {
        HStack(spacing: 10) {
            Circle().fill(account.tint.color).frame(width: 9, height: 9)
            Text(account.email).font(.system(size: 14)).foregroundStyle(GNToken.text2.color)
        }
        .padding(.horizontal, 16)
        .frame(height: 34)
        .overlay(Capsule().strokeBorder(GNToken.border.color, lineWidth: 1.5))
        .accessibilityElement(children: .combine)
    }
}

/// "Add your inboxes": address, app password, connecting and connected, on the same window.
private struct InboxStepContent: View {
    @Bindable var model: OnboardingModel
    @FocusState private var focused: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(title).font(.system(size: 28, weight: .semibold)).foregroundStyle(GNToken.text.color).padding(.bottom, 10)
            Text(subtitle).font(.system(size: 14.5)).foregroundStyle(GNToken.text2.color)
                .lineSpacing(5).fixedSize(horizontal: false, vertical: true).frame(maxWidth: 380, alignment: .leading)
                .padding(.bottom, 20)
            content
            Spacer(minLength: 0)
        }
        .padding(.leading, 44)
        .padding(.top, 52)
        .padding(.trailing, 32)
        .animation(.easeOut(duration: 0.18), value: model.entry)
        .sheet(isPresented: $model.showsStepByStep) { AppPasswordStepsSheet { model.showsStepByStep = false } }
    }

    private var title: String {
        switch model.entry {
        case .email, .password: "Add your inboxes"
        case .connecting: "Connecting…"
        case .connected: model.accounts.count > 1 ? "Inboxes connected" : "Inbox connected"
        }
    }

    private var subtitle: String {
        switch model.entry {
        case .email: "Gmail and Google Workspace for now. Copera Mail signs in with an app password, so Google never needs to approve it."
        case .password: "Copera Mail can't use your Google password. Google makes a separate 16-letter app password for it."
        case .connecting: "Checking the app password with Google."
        case .connected: "Your mail starts syncing as soon as you continue."
        }
    }

    @ViewBuilder
    private var content: some View {
        switch model.entry {
        case .email:
            InboxEmailField(email: $model.email, isWorkspace: model.isWorkspace) { model.continueWithEmail() }
                .focused($focused).onAppear { focused = true }.frame(maxWidth: 380)
            if !model.accounts.isEmpty { chips.padding(.top, 14) }
            HStack(spacing: 10) {
                if model.accounts.isEmpty { secondary(model.mode == .addInbox ? "Cancel" : "Not Now") { model.skip() } }
                primary("Continue", enabled: model.emailIsValid) { model.continueWithEmail() }
            }
            .padding(.top, 22)
        case .password:
            AccountChip(account: OnboardingAccount(email: model.email, initial: "", tint: AccountPalette.entries[0].tint)).padding(.bottom, 12)
            AppPasswordSteps(
                password: $model.password, showsSteps: $model.showsStepByStep, isComplete: model.passwordIsComplete,
                onSubmit: { model.connect() }, focused: $focused
            )
            .frame(maxWidth: 380)
            if let problem = model.problem {
                Text(problem).font(GNFont.hint).foregroundStyle(GNToken.danger.color)
                    .fixedSize(horizontal: false, vertical: true).frame(maxWidth: 380, alignment: .leading).padding(.top, 8)
            }
            HStack(spacing: 10) {
                secondary("Back") { model.backToEmail() }
                primary("Connect", enabled: model.passwordIsComplete) { model.connect() }
            }
            .padding(.top, 20)
        case .connecting:
            HStack(spacing: 12) {
                ProgressView().controlSize(.small)
                Text(model.email).font(.system(size: 14)).foregroundStyle(GNToken.text2.color)
            }
            secondary("Cancel") { model.cancelConnect() }.padding(.top, 22)
        case .connected:
            chips
            HStack(spacing: 10) {
                secondary("Add another inbox") { model.addAnother() }
                primary("Continue", enabled: true) { model.finishInboxes() }
            }
            .padding(.top, 22)
        }
    }

    private var chips: some View {
        VStack(alignment: .leading, spacing: 8) {
            ForEach(model.accounts, id: \.email) { account in
                HStack(spacing: 8) {
                    if model.entry == .connected {
                        Image(systemName: "checkmark.circle.fill").foregroundStyle(GNToken.ok.color).accessibilityHidden(true)
                    }
                    AccountChip(account: account)
                }
            }
        }
    }

    private func primary(_ title: String, enabled: Bool, action: @escaping () -> Void) -> some View {
        Button(title, action: action).buttonStyle(GNPrimaryButtonStyle()).keyboardShortcut(.defaultAction).disabled(!enabled)
    }

    private func secondary(_ title: String, action: @escaping () -> Void) -> some View {
        Button(title, action: action).buttonStyle(GNSecondaryButtonStyle())
    }
}
