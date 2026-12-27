import AppKit
import GNCore
import GNDesign
import SwiftUI

struct GeneralPane: View {
    let model: SettingsModel
    @State private var reader = DefaultMailReader.current()
    @State private var preview = CodeHUDPreview()

    private var display: LoginCodeDisplay { model.preferences.app.general.loginCodeDisplay }
    private var hudPosition: CodeHUDPosition { model.preferences.app.general.codeHUDPosition }
    private var hudOffset: Double { model.preferences.app.general.codeHUDOffset }
    private var stay: DisplayDuration { model.preferences.app.general.codeDisplayDuration }

    var body: some View {
        SettingsColumns {
            SettingsGroup(title: "Keys and sounds") {
                GNSettingsCard {
                    PopupRow(title: "Delete Key", selection: model.binding(\.general.deleteKey), label: \.settingsTitle)
                    PopupRow(title: "Keyboard Shortcuts", selection: model.binding(\.shortcuts.set), label: \.settingsTitle)
                    SwitchRow(title: "Play sound effects for actions", isOn: model.binding(\.general.playSoundEffects))
                }
            }
            SettingsGroup(title: "Sign-in Codes") {
                GNSettingsCard {
                    PopupRow(
                        title: "Login codes", hint: "How a code that arrives while Copera Mail is in the background is shown.",
                        selection: model.binding(\.general.loginCodeDisplay), label: \.settingsTitle
                    )
                    SwitchRow(title: "Copy the code automatically", isOn: model.binding(\.general.copyLoginCodeAutomatically))
                    SwitchRow(title: "Clear the clipboard 90 seconds after copying a code", isOn: model.binding(\.general.clearClipboardAfterCode))
                    if display != .notification {
                        GNSettingsRow("Keep on screen for", hint: "Hovering pauses the timer. \"Until dismissed\" stays until you close it.") {
                            GNPopup(
                                selection: model.binding(\.general.codeDisplayDuration),
                                options: DisplayDuration.allCases.map { .init($0.settingsTitle, value: $0) }
                            )
                        }
                    }
                    if display == .notch {
                        GNSettingsRow("Notch Preview", hint: "Macs without a notch show a pill under the menu bar.") {
                            Button("Preview") { preview.showIsland(stay: stay) }
                                .buttonStyle(GNSecondaryButtonStyle())
                        }
                    }
                    if display == .hud {
                        GNSettingsRow("Pop-up Position") {
                            HStack(spacing: 8) {
                                GNPopup(
                                    selection: model.binding(\.general.codeHUDPosition),
                                    options: CodeHUDPosition.allCases.map { .init($0.settingsTitle, value: $0) }
                                )
                                Button("Preview") { preview.show(position: hudPosition, offset: hudOffset, stay: stay) }
                                    .buttonStyle(GNSecondaryButtonStyle())
                            }
                        }
                        GNSettingsRow("Distance from Edge", hint: "How far the pop-up sits from the top or bottom of the screen.") {
                            HStack(spacing: 10) {
                                Slider(value: model.binding(\.general.codeHUDOffset), in: CodeHUDPlacement.offsetRange, step: 10)
                                    .frame(width: 140)
                                    .accessibilityLabel("Distance from edge")
                                Text("\(Int(model.preferences.app.general.codeHUDOffset)) pt").font(GNFont.mono).foregroundStyle(GNToken.text2.color)
                                    .frame(width: 48, alignment: .trailing)
                            }
                        }
                    }
                }
            }
        } trailing: {
            SettingsGroup(title: "Menu Bar and Dock") {
                GNSettingsCard {
                    SwitchRow(title: "Hide Dock icon", hint: "Copera Mail keeps running in the menu bar.", isOn: model.binding(\.general.hideDockIcon))
                    SwitchRow(title: "Show Dock badge", isOn: model.binding(\.general.showDockBadge))
                    SwitchRow(title: "Show menu bar item", isOn: model.binding(\.general.showMenuBarItem))
                }
            }
            SettingsGroup(title: "Default Email Reader") {
                GNSettingsCard {
                    GNSettingsRow(reader.isGNative ? "Copera Mail is the default" : "Currently \(reader.name)") {
                        Button("Make Copera Mail Default") { reader = DefaultMailReader.makeGNativeDefault() }
                            .buttonStyle(GNSecondaryButtonStyle())
                            .disabled(reader.isGNative)
                    }
                }
            }
            if display == .hud {
                SettingsGroup(title: "What the pop-up looks like") {
                    PreviewPanel { LoginCodePreview() }
                }
            }
        }
        // While the preview is up, the controls move it live.
        .onChange(of: hudPosition) { preview.update(position: hudPosition, offset: hudOffset, stay: stay) }
        .onChange(of: hudOffset) { preview.update(position: hudPosition, offset: hudOffset, stay: stay) }
        .onChange(of: display) { preview.dismiss() }
        .onDisappear { preview.dismiss() }
    }
}

/// The program that handles `mailto:` links now.
struct DefaultMailReader {
    var name: String
    var isGNative: Bool

    static func current() -> DefaultMailReader {
        guard let probe = URL(string: "mailto:someone@example.com"), let app = NSWorkspace.shared.urlForApplication(toOpen: probe) else {
            return DefaultMailReader(name: "none", isGNative: false)
        }
        let name = FileManager.default.displayName(atPath: app.path).replacingOccurrences(of: ".app", with: "")
        return DefaultMailReader(name: name, isGNative: Bundle(url: app)?.bundleIdentifier == Bundle.main.bundleIdentifier)
    }

    /// Asks macOS to make this app the `mailto:` handler (the system confirms with the user).
    @MainActor
    static func makeGNativeDefault() -> DefaultMailReader {
        NSWorkspace.shared.setDefaultApplication(at: Bundle.main.bundleURL, toOpenURLsWithScheme: "mailto") { _ in }
        return current()
    }
}

/// The login code pop-up with fictional content.
struct LoginCodePreview: View {
    var body: some View {
        HStack(spacing: 14) {
            Image(systemName: "arrow.triangle.branch")
                .font(.system(size: 16))
                .foregroundStyle(GNToken.accN.color)
                .frame(width: 40, height: 40)
                .overlay(Circle().strokeBorder(GNToken.accN.color, lineWidth: 3))
            VStack(alignment: .leading, spacing: 2) {
                Text("Forge sign-in code, to Nodo").font(GNFont.hint).foregroundStyle(GNToken.text2.color)
                Text("482 913").font(.system(size: 22, weight: .semibold, design: .monospaced)).foregroundStyle(GNToken.text.color)
            }
            Spacer(minLength: 8)
            Label("Copy", systemImage: "doc.on.doc").font(GNFont.control).foregroundStyle(GNToken.onBtn.color)
                .padding(.horizontal, 14).frame(height: 32)
                .background(GNToken.btn.color, in: RoundedRectangle(cornerRadius: GNRadius.field, style: .continuous))
        }
        .padding(14)
        .background(GNToken.bgRaised.color, in: RoundedRectangle(cornerRadius: GNRadius.sheet, style: .continuous))
        .overlay(RoundedRectangle(cornerRadius: GNRadius.sheet, style: .continuous).strokeBorder(GNToken.border.color))
        .accessibilityElement(children: .combine)
    }
}
