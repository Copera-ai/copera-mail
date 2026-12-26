import GNDesign
import SwiftUI

/// Shown when the real data has no account yet: "Add Account" opens the inbox step of the onboarding (address and app password),
/// or the screen tells why the services could not start.
struct NoAccountsView: View {
    let model: MainWindowModel

    var body: some View {
        VStack(spacing: 16) {
            AccountSpool(.add).scaleEffect(1.6).frame(width: 72, height: 72)
            Text("No Accounts").font(GNFont.subject).foregroundStyle(GNToken.text.color)
            Text(message)
                .font(GNFont.body)
                .foregroundStyle(GNToken.text2.color)
                .multilineTextAlignment(.center)
                .frame(maxWidth: 360)
                .fixedSize(horizontal: false, vertical: true)
            Button("Add Account") { model.addAccount() }
                .buttonStyle(GNPrimaryButtonStyle())
                .disabled(model.startupProblem != nil)
                .keyboardShortcut(.defaultAction)
        }
        .padding(40)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(GNToken.bgSurface.color)
        .overlay(alignment: .bottom) { ToastHost(model: model).padding(.bottom, 30) }
    }

    private var message: String {
        model.startupProblem ?? "Add a Gmail account to read your mail here. You connect with an app password from your Google account."
    }
}

#if DEBUG
#Preview("No Accounts · dark") { NoAccountsView(model: .live(colors: AccountColorStore())).preferredColorScheme(.dark).frame(width: 900, height: 600) }
#Preview("No Accounts · light") { NoAccountsView(model: .live(colors: AccountColorStore())).preferredColorScheme(.light).frame(width: 900, height: 600) }
#endif
