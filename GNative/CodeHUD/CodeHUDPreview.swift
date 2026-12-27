import Foundation
import GNAppCore
import GNCore
import GNDesign
import Observation
import UserNotifications

extension DisplayDuration {
    /// The timer of the island or the card; `nil` when it stays until dismissed.
    var duration: Duration? { seconds.map { .seconds($0) } }
}

/// The sign-in pop-up as Settings › General shows it: the real card with a made-up code, at the position and distance being chosen.
/// It has no action, so nothing is copied, and it touches no mail, so nothing is marked read.
@MainActor
@Observable
final class CodeHUDPreview {
    @ObservationIgnored private let controller = CodeHUDController()
    @ObservationIgnored private let island = CodeIslandController()
    /// The card the settings preview shows stays for the chosen time, or briefly when the choice is a long one.

    static let content = HUDContent(
        kind: .code("123 456"), source: "Example, to you", tint: AccountPalette.entries[8].tint, symbol: "number"
    )

    var isShowing: Bool { controller.isShowing }
    /// macOS notifications are off for the app (checked on appear and on every system preview).
    var notificationsDenied = false

    /// Settings › Notifications › Preview: shows what real mail would do for the chosen delivery. The island for the notch, a real
    /// notification (fictional text, same category and sound as mail) through Notification Center for the system; nothing for None.
    func previewMail(delivery: NotificationDelivery, stay: DisplayDuration, sound: Bool, action: BannerAction) {
        if delivery.showsInNotch {
            showMailIsland(stay: stay, action: action)
        } else {
            dismiss()
        }
        guard delivery.showsInSystem else { return }
        Task { [weak self] in
            let granted = await SystemNotificationCenter().prepare(banner: action)
            self?.notificationsDenied = !granted
            guard granted else { return }
            let content = Self.mailContent(action: action)
            guard case let .mail(subject, snippet) = content.kind else { return }
            // The same content shape as real mail (category and sound); its payload names no account, so a click opens nothing.
            let note = UNMutableNotificationContent()
            note.title = content.source
            note.body = "\(subject)\n\(snippet)"
            note.categoryIdentifier = NotificationAction.newMail
            if sound && !delivery.showsInNotch { note.sound = UNNotificationSound(named: UNNotificationSoundName("copera-mail.caf")) }
            try? await UNUserNotificationCenter.current().add(UNNotificationRequest(identifier: "gn.preview.\(UUID().uuidString)", content: note, trigger: nil))
        }
    }

    func refreshPermission() async {
        let status = await UNUserNotificationCenter.current().notificationSettings().authorizationStatus
        notificationsDenied = status == .denied
    }

    func show(position: CodeHUDPosition, offset: Double, stay: DisplayDuration) {
        controller.show(Self.content, position: position, offset: offset, duration: stay.duration, action: nil)
    }

    /// The position or the distance changed: the card, if it is up, moves with it.
    func update(position: CodeHUDPosition, offset: Double, stay: DisplayDuration) {
        controller.reposition(position: position, offset: offset, keepFor: stay.duration)
    }

    /// The notch island with the made-up code. Its button copies nothing.
    func showIsland(stay: DisplayDuration) {
        controller.dismiss()
        island.dismissAll()
        island.present(Self.content, stay: stay.duration)
    }

    /// The made-up message of the previews, with the Banner Action the user chose.
    static func mailContent(action: BannerAction) -> HUDContent {
        HUDContent.newMail(
            sender: "Tomás Rey", subject: "Q1 roadmap: your cut by Tuesday",
            snippet: "Could you send your section before the planning call? I will merge it Wednesday.",
            tint: AccountPalette.entries[8].tint, action: action
        ).inAccount("Nodo")
    }

    /// The notch island with a made-up message (Settings › Notifications › Preview). Its buttons touch no mail.
    func showMailIsland(stay: DisplayDuration, action: BannerAction) {
        controller.dismiss()
        island.dismissAll()
        island.present(Self.mailContent(action: action), stay: stay.duration, mail: MailActions(banner: {}, reply: {}))
    }

    func dismiss() {
        controller.dismiss()
        island.dismissAll()
    }
}
