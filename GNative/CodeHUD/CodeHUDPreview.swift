import GNCore
import GNDesign
import Observation

/// The sign-in pop-up as Settings › General shows it: the real card with a made-up code, at the position and distance being chosen.
/// It has no action, so nothing is copied, and it touches no mail, so nothing is marked read.
@MainActor
@Observable
final class CodeHUDPreview {
    @ObservationIgnored private let controller = CodeHUDController()
    @ObservationIgnored private let island = CodeIslandController()
    private static let duration: Duration = .seconds(4)

    static let content = HUDContent(
        kind: .code("123 456"), source: "Example, to you", tint: AccountPalette.entries[8].tint, symbol: "number"
    )

    var isShowing: Bool { controller.isShowing }

    func show(position: CodeHUDPosition, offset: Double) {
        controller.show(Self.content, position: position, offset: offset, duration: Self.duration, action: nil)
    }

    /// The position or the distance changed: the card, if it is up, moves with it.
    func update(position: CodeHUDPosition, offset: Double) {
        controller.reposition(position: position, offset: offset, keepFor: Self.duration)
    }

    /// The notch island with the made-up code. Its button copies nothing.
    func showIsland() {
        controller.dismiss()
        island.dismissAll()
        island.present(Self.content)
    }

    static let mailContent = HUDContent(
        kind: .mail(subject: "Q1 roadmap: your cut by Tuesday", snippet: "Could you send your section before the planning call? I will merge it Wednesday."),
        source: "Tomás Rey", tint: AccountPalette.entries[8].tint, symbol: "envelope"
    )

    /// The notch island with a made-up message (Settings › Notifications › Preview). A click opens nothing.
    func showMailIsland() {
        controller.dismiss()
        island.dismissAll()
        island.present(Self.mailContent)
    }

    func dismiss() {
        controller.dismiss()
        island.dismissAll()
    }
}
