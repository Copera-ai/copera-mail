import AppKit
import GNCore
import GNDesign
import SwiftUI

/// The new-message card of the notch island: avatar with the account ring, sender, subject, snippet, the account, the Banner Action,
/// Reply and a close button. The island and the Settings preview draw this same view.
struct MailIslandCard: View {
    let content: HUDContent
    /// Other messages that arrived while this one was on screen.
    var extra = 0
    /// Set once the Banner Action ran: the card shows it instead of the message.
    var confirmation: String?
    /// The pointer is on the card: the buttons and the close button show.
    var showsActions = true
    /// The colour behind the avatar's gap ring: the surface the card sits on.
    var gap: Color = .black
    var onOpen: () -> Void = {}
    var onBanner: () -> Void = {}
    var onReply: () -> Void = {}
    var onClose: () -> Void = {}

    var body: some View {
        Group {
            if let confirmation {
                HStack(spacing: 8) {
                    Image(systemName: "checkmark.circle.fill").foregroundStyle(content.tint.color)
                    Text(confirmation).font(GNFont.title).foregroundStyle(GNToken.text.color)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .accessibilityElement(children: .combine)
            } else {
                details
            }
        }
        .padding(.horizontal, 16)
        .padding(.top, 10)
        .padding(.bottom, 14)
        .frame(height: showsActions || confirmation != nil ? CodeIslandGeometry.mailContentHeight : restingHeight, alignment: .top)
    }

    private var restingHeight: CGFloat { CodeIslandGeometry.mailContentHeight - CodeIslandGeometry.mailActionsHeight }

    private var subject: String {
        if case let .mail(subject, _) = content.kind { return subject }
        return ""
    }

    private var snippet: String {
        if case let .mail(_, snippet) = content.kind { return snippet }
        return ""
    }

    private var details: some View {
        let card = content.mail
        return VStack(alignment: .leading, spacing: 10) {
            HStack(alignment: .top, spacing: 10) {
                SenderAvatar(.unread, tint: content.tint, initials: card?.initials ?? "", image: logo, gapColor: gap)
                    .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 2) {
                    HStack(spacing: 6) {
                        Text(content.source).font(GNFont.senderUnread).foregroundStyle(GNToken.text.color).lineLimit(1)
                        Circle().fill(content.tint.color).frame(width: 7, height: 7).accessibilityHidden(true)
                        Text(card?.accountName ?? "").font(GNFont.hint).foregroundStyle(GNToken.text3.color).lineLimit(1)
                        Spacer(minLength: 6)
                        if extra > 0 {
                            Text("+\(extra)").font(GNFont.counter).foregroundStyle(GNToken.text3.color).accessibilityLabel("\(extra) more arrived")
                        }
                        Text(card?.timeText ?? "").font(GNFont.hint).foregroundStyle(GNToken.text3.color)
                    }
                    Text(subject).font(GNFont.control).foregroundStyle(GNToken.text.color).lineLimit(1)
                    Text(snippet).font(GNFont.hint).foregroundStyle(GNToken.text2.color).lineLimit(1)
                }
                .contentShape(Rectangle())
                .onTapGesture(perform: onOpen)
                .accessibilityElement(children: .combine)
                .accessibilityAddTraits(.isButton)
                .accessibilityHint("Opens the conversation")
                if showsActions {
                    Button(action: onClose) {
                        Image(systemName: "xmark").font(.system(size: 9, weight: .bold)).foregroundStyle(GNToken.text3.color).frame(width: 20, height: 20)
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel("Close")
                    .transition(.opacity)
                }
            }
            if showsActions {
                HStack(spacing: 8) {
                    Spacer(minLength: 8)
                    Button(action: onBanner) { Label(card?.bannerTitle ?? "Archive", systemImage: card?.bannerSymbol ?? "archivebox") }
                        .buttonStyle(GNPrimaryButtonStyle())
                    Button(action: onReply) { Label("Reply", systemImage: "arrowshape.turn.up.left") }
                        .buttonStyle(GNSecondaryButtonStyle())
                }
                .transition(.opacity)
            }
        }
    }

    private var logo: Image? {
        guard let url = content.logoURL, let image = NSImage(contentsOf: url) else { return nil }
        return Image(nsImage: image)
    }
}

/// Settings › Notifications: the notch card as a static picture, with the island's black surface and shape.
struct NotchCardPreview: View {
    let content: HUDContent
    /// Hovering the card reveals the actions, as on the island.
    @State private var hovered = false

    var body: some View {
        MailIslandCard(content: content, showsActions: hovered)
            .frame(maxWidth: .infinity)
            .background(Color.black, in: RoundedRectangle(cornerRadius: 26, style: .continuous))
            .onHover { inside in withAnimation(.easeInOut(duration: 0.18)) { hovered = inside } }
            .environment(\.colorScheme, .dark)
            .accessibilityElement(children: .contain)
    }
}

#if DEBUG
#Preview("Mail island · dark") {
    VStack(spacing: 12) {
        NotchCardPreview(content: CodeHUDPreview.mailContent(action: .archive))
        MailIslandCard(content: CodeHUDPreview.mailContent(action: .trash), extra: 2).background(GNToken.bgRaised.color)
    }
    .frame(width: 420).padding(20).background(GNToken.bgSurface.color).preferredColorScheme(.dark)
}

#Preview("Mail island · light") {
    MailIslandCard(content: CodeHUDPreview.mailContent(action: .archive), gap: GNToken.bgRaised.color).background(GNToken.bgRaised.color)
        .frame(width: 420).padding(20).background(GNToken.bgSurface.color).preferredColorScheme(.light)
}
#endif
