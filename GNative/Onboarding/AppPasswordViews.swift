import AppKit
import GNAppCore
import GNDesign
import SwiftUI

/// Where the app password help sends the user.
enum AppPasswordLinks {
    // The literal is a constant, valid address.
    static let appPasswords = URL(string: "https://myaccount.google.com/apppasswords") ?? URL(fileURLWithPath: "/")
}

/// The email field of "Add your inboxes", with the Workspace tag on a custom domain.
struct InboxEmailField: View {
    @Binding var email: String
    let isWorkspace: Bool
    var onSubmit: () -> Void

    var body: some View {
        HStack(spacing: 8) {
            TextField("Email address", text: $email)
                .textFieldStyle(.plain)
                .textContentType(.username)
                .autocorrectionDisabled()
                .onSubmit(onSubmit)
            if isWorkspace {
                Text("Google Workspace").font(GNFont.hint).foregroundStyle(GNToken.text2.color)
                    .padding(.horizontal, 8).frame(height: 20)
                    .background(GNToken.bgRaised.color, in: Capsule())
                    .accessibilityLabel("Google Workspace address")
            }
        }
        .font(.system(size: 14))
        .foregroundStyle(GNToken.text.color)
        .padding(.horizontal, 12)
        .frame(height: 36)
        .background(GNToken.bgInset.color, in: RoundedRectangle(cornerRadius: GNRadius.field, style: .continuous))
        .accessibilityLabel("Email address")
    }
}

/// The app password field: spaces are accepted (Google shows the 16 letters in groups) and stripped when connecting.
struct AppPasswordField: View {
    @Binding var password: String
    var placeholder = "App password"
    var onSubmit: () -> Void

    var body: some View {
        SecureField(placeholder, text: $password)
            .textFieldStyle(.plain)
            .textContentType(.password)
            .font(.system(size: 14, design: .monospaced))
            .foregroundStyle(GNToken.text.color)
            .onSubmit(onSubmit)
            .padding(.horizontal, 12)
            .frame(height: 36)
            .background(GNToken.bgInset.color, in: RoundedRectangle(cornerRadius: GNRadius.field, style: .continuous))
            .accessibilityLabel(placeholder)
    }
}

/// The footer under the password: what it needs, the link to Google and the step-by-step sheet.
struct AppPasswordHelp: View {
    @Binding var showsSteps: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text("Needs 2-Step Verification and an app password.").font(GNFont.hint).foregroundStyle(GNToken.text2.color)
            HStack(spacing: 14) {
                Button("Open App passwords") { NSWorkspace.shared.open(AppPasswordLinks.appPasswords) }
                Button("Step by step") { showsSteps = true }
            }
            .buttonStyle(.plain)
            .font(GNFont.hint.weight(.semibold))
            .foregroundStyle(GNToken.accP.color)
        }
    }
}

/// The in-app sheet with the five steps and the notes.
struct AppPasswordStepsSheet: View {
    var onClose: () -> Void

    private let steps = [
        "Turn on 2-Step Verification for your Google account.",
        "Open the App passwords page in your Google account.",
        "Name the app password “Copera Mail”.",
        "Copy the 16 letters Google shows.",
        "Paste them into Copera Mail.",
    ]
    private let notes = [
        "Workspace admins can turn app passwords off.",
        "Changing your Google password revokes every app password.",
        "Each account needs its own app password.",
    ]

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("Create an app password").font(.system(size: 20, weight: .semibold)).foregroundStyle(GNToken.text.color)
            VStack(alignment: .leading, spacing: 10) {
                ForEach(Array(steps.enumerated()), id: \.offset) { index, text in
                    HStack(alignment: .top, spacing: 12) {
                        Text("\(index + 1)").font(.system(size: 11, weight: .bold)).foregroundStyle(GNToken.onAcc.color)
                            .frame(width: 22, height: 22).background(GNToken.accP.color, in: Circle())
                        Text(text).font(.system(size: 13.5)).foregroundStyle(GNToken.text.color)
                            .fixedSize(horizontal: false, vertical: true).frame(minHeight: 22, alignment: .leading)
                    }
                    .accessibilityElement(children: .combine)
                }
            }
            VStack(alignment: .leading, spacing: 6) {
                ForEach(notes, id: \.self) { note in
                    Text("• " + note).font(GNFont.hint).foregroundStyle(GNToken.text2.color).fixedSize(horizontal: false, vertical: true)
                }
            }
            HStack(spacing: 10) {
                Button("Open App passwords") { NSWorkspace.shared.open(AppPasswordLinks.appPasswords) }.buttonStyle(GNSecondaryButtonStyle())
                Button("Done", action: onClose).buttonStyle(GNPrimaryButtonStyle()).keyboardShortcut(.defaultAction)
            }
        }
        .padding(28)
        .frame(width: 400, alignment: .leading)
        .background(GNToken.bgSurface.color)
    }
}
