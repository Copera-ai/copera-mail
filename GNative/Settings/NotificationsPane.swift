import AppKit
import GNCore
import GNDesign
import SwiftUI

struct NotificationsPane: View {
    let model: SettingsModel
    @State private var preview = CodeHUDPreview()

    var body: some View {
        content
            .task { await preview.refreshPermission() }
            .onDisappear { preview.dismiss() }
    }

    private var content: some View {
        VStack(alignment: .leading, spacing: GNSpacing.xl) {
            SettingsColumns {
                SettingsGroup(title: "Alerts") {
                    GNSettingsCard {
                        GNSettingsRow(
                            "Alerts",
                            hint: "Alerts stay on screen until you click them. Banners disappear by themselves after a few seconds. "
                                + "macOS decides how long, not Copera Mail: choose the style for Copera Mail in System Settings."
                        ) {
                            Button("Open Notification Settings") {
                                if let url = URL(string: "x-apple.systempreferences:com.apple.Notifications-Settings.extension") {
                                    NSWorkspace.shared.open(url)
                                }
                            }
                            .buttonStyle(GNSecondaryButtonStyle())
                        }
                    }
                }
                SettingsGroup(title: "New Mail") {
                    GNSettingsCard {
                        SwitchRow(title: "Notify me about new mail", isOn: model.binding(\.notifications.enabled))
                        PopupRow(title: "Banner Action", selection: model.binding(\.notifications.bannerAction), label: \.settingsTitle)
                        deliveryRow
                        if model.preferences.app.notifications.delivery.showsInNotch { durationRow }
                        if model.preferences.app.notifications.delivery.showsInSystem, preview.notificationsDenied { deniedRow }
                        soundRow
                        SwitchRow(title: "Show unread count in menu bar", isOn: model.binding(\.general.showUnreadCountInMenuBar))
                    }
                }
            } trailing: {
                let notifications = model.preferences.app.notifications
                let notch = notifications.delivery.showsInNotch
                SettingsGroup(
                    title: notch ? "New mail with these settings" : "A banner with these settings", footnote: "The first button is the Banner Action."
                ) {
                    PreviewPanel {
                        VStack(spacing: GNSpacing.m) {
                            if notch { NotchCardPreview(content: CodeHUDPreview.mailContent(action: notifications.bannerAction)) }
                            if notifications.delivery.showsInSystem || !notch { BannerPreview(action: notifications.bannerAction) }
                        }
                    }
                }
            }
            SettingsGroup(title: "Accounts") {
                GNSettingsCard {
                    ForEach(model.accounts) { account in AccountNotificationRow(model: model, account: account) }
                }
            }
        }
    }

    private var deliveryRow: some View {
        // The longest title would squeeze a GNSettingsRow's label into a column of letters: this row keeps its label whole.
        HStack(spacing: GNSpacing.m) {
            Text("Show new mail in").font(GNFont.control).foregroundStyle(GNToken.text.color).fixedSize()
            Spacer(minLength: GNSpacing.m)
            GNPopup(selection: model.binding(\.notifications.delivery), options: DeliveryOptions.global)
            Button("Preview") {
                let notifications = model.preferences.app.notifications
                preview.previewMail(
                    delivery: notifications.delivery, stay: notifications.notchMailDuration, sound: notifications.sound == .standard,
                    action: notifications.bannerAction
                )
            }
            .buttonStyle(GNSecondaryButtonStyle())
            .disabled(model.preferences.app.notifications.delivery == .none)
        }
        .padding(.horizontal, GNSpacing.l)
        .padding(.vertical, GNSpacing.s)
        .frame(maxWidth: .infinity, minHeight: GNSize.settingsRow, alignment: .leading)
    }

    private var deniedRow: some View {
        GNSettingsRow("Notifications are off for Copera Mail in System Settings") {
            Button("Open System Settings") {
                if let url = URL(string: "x-apple.systempreferences:com.apple.Notifications-Settings.extension") { NSWorkspace.shared.open(url) }
            }
            .buttonStyle(GNSecondaryButtonStyle())
        }
    }

    private var durationRow: some View {
        GNSettingsRow("Keep in the notch for", hint: "Hovering pauses the timer.") {
            GNPopup(selection: model.binding(\.notifications.notchMailDuration), options: DisplayDuration.allCases.map { .init($0.settingsTitle, value: $0) })
        }
    }

    private var soundRow: some View {
        GNSettingsRow("Sound", hint: "Custom: .aiff, .wav or .caf, up to 30 seconds.") {
            HStack(spacing: 8) {
                GNPopup(selection: model.binding(\.notifications.sound), options: NotificationSound.allCases.map { .init($0.settingsTitle, value: $0) })
                Button("Preview") { NotificationSoundPlayer.preview(model.preferences.app.notifications.sound) }
                    .buttonStyle(GNSecondaryButtonStyle())
            }
        }
    }
}

/// Plays the new-mail sound (the bundled `copera-mail.caf`).
@MainActor
enum NotificationSoundPlayer {
    static func preview(_ sound: NotificationSound) {
        guard sound == .standard else { return }
        play()
    }

    /// The island's own sound for a notch-only delivery; the caller already checked the sound settings.
    static func play() {
        if let url = Bundle.main.url(forResource: "copera-mail", withExtension: "caf") {
            NSSound(contentsOf: url, byReference: true)?.play()
        }
    }
}

/// The popup of "Show new mail in": the four places, and for one inbox a first "Same as default (…)" that follows the global choice.
enum DeliveryOptions {
    static var global: [GNPopup<NotificationDelivery>.Option] { NotificationDelivery.allCases.map { .init($0.settingsTitle, value: $0) } }

    static func account(globalChoice: NotificationDelivery) -> [GNPopup<NotificationDelivery?>.Option] {
        let same = GNPopup<NotificationDelivery?>.Option("Default (\(globalChoice.settingsTitle.replacingOccurrences(of: " and ", with: " + ")))", value: nil)
        return [same] + NotificationDelivery.allCases.map { .init($0.settingsTitle, value: Optional($0)) }
    }
}

/// One account's line: dot, name and address, what to notify about and a switch in the account colour.
private struct AccountNotificationRow: View {
    let model: SettingsModel
    let account: RailAccount

    var body: some View {
        let scope = model.binding(account.id, \.notify)
        let isOn = Binding(
            get: { scope.wrappedValue != .none },
            set: { scope.wrappedValue = $0 ? (scope.wrappedValue == .none ? .all : scope.wrappedValue) : .none }
        )
        HStack(spacing: GNSpacing.m) {
            Circle().fill(model.tint(for: account.id).color).frame(width: 10, height: 10).accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                Text(account.name).font(GNFont.control).foregroundStyle(GNToken.text.color)
                Text(account.email).font(GNFont.hint).foregroundStyle(GNToken.text3.color)
            }
            Spacer()
            GNPopup(selection: scope, options: NotifyScope.allCases.map { .init($0.settingsTitle, value: $0) })
            GNPopup(
                selection: model.binding(account.id, \.delivery),
                options: DeliveryOptions.account(globalChoice: model.preferences.app.notifications.delivery), width: 340
            )
            Color.clear.frame(width: 0, height: 0).settingsSwitch(isOn, tint: model.tint(for: account.id), label: "Notifications for \(account.name)")
        }
        .padding(.horizontal, GNSpacing.l)
        .padding(.vertical, GNSpacing.s)
        .frame(minHeight: GNSize.settingsRow + 20)
    }
}

/// A notification banner with fictional content; the first button is the banner action.
struct BannerPreview: View {
    let action: BannerAction

    var body: some View {
        PreviewCard {
            VStack(alignment: .leading, spacing: 10) {
                HStack(spacing: 10) {
                    Text("TR").font(.system(size: 12, weight: .bold)).foregroundStyle(GNToken.onAcc.color)
                        .frame(width: 36, height: 36).background(GNToken.accN.color, in: Circle())
                    VStack(alignment: .leading, spacing: 2) {
                        HStack {
                            Text("Tomás Rey").font(GNFont.control).fontWeight(.bold)
                            Spacer()
                            Text("now").font(GNFont.hint).foregroundStyle(GNToken.text3.color)
                        }
                        Text("Q1 roadmap: your cut by Tuesday").font(GNFont.control).foregroundStyle(GNToken.text2.color)
                    }
                }
                HStack(spacing: 8) {
                    Label(action.settingsTitle, systemImage: action.symbol).font(GNFont.control).foregroundStyle(GNToken.onBtn.color)
                        .frame(maxWidth: .infinity).frame(height: 36)
                        .background(GNToken.btn.color, in: RoundedRectangle(cornerRadius: GNRadius.field, style: .continuous))
                    Label("Reply", systemImage: "arrowshape.turn.up.left").font(GNFont.control)
                        .frame(maxWidth: .infinity).frame(height: 36)
                        .overlay(RoundedRectangle(cornerRadius: GNRadius.field, style: .continuous).strokeBorder(GNToken.border.color))
                }
                .foregroundStyle(GNToken.text.color)
            }
            .foregroundStyle(GNToken.text.color)
        }
    }
}
