import GNAppCore
import GNCore
import GNDesign
import SwiftUI

/// "Send mail as" addresses of one account. Gmail's IMAP cannot list them, so the user adds the ones verified in Gmail. Every change is
/// saved at once; the composer's sender menu reads the same list.
struct AliasesCard: View {
    let account: RailAccount
    let admin: any AccountAdmin
    @State private var aliases: [EmailAddress]
    @State private var address = ""
    @State private var name = ""
    @State private var problem: String?
    @State private var saving = false

    /// `initial` lets the capture and previews start with a list; the live page loads it from the account.
    init(account: RailAccount, admin: any AccountAdmin, initial: [EmailAddress] = []) {
        self.account = account
        self.admin = admin
        _aliases = State(initialValue: initial)
    }

    var body: some View {
        GNSettingsCard {
            ForEach(aliases, id: \.email) { alias in
                GNSettingsRow(alias.name ?? "No name") {
                    HStack(spacing: 10) {
                        Text(alias.email).font(GNFont.control).foregroundStyle(GNToken.text2.color).textSelection(.enabled)
                        Button("Remove") { remove(alias) }.buttonStyle(GNSecondaryButtonStyle()).disabled(saving)
                    }
                }
            }
            GNSettingsRow("Add an alias") {
                HStack(spacing: 8) {
                    SettingsTextField(placeholder: "name@example.com", text: $address, width: 200)
                        .onSubmit { add() }
                    SettingsTextField(placeholder: "Name (optional)", text: $name, width: 140)
                        .onSubmit { add() }
                    Button("Add") { add() }
                        .buttonStyle(GNPrimaryButtonStyle())
                        .disabled(saving || address.trimmingCharacters(in: .whitespaces).isEmpty)
                }
            }
            VStack(alignment: .leading, spacing: 4) {
                if let problem { Text(problem).font(GNFont.hint).foregroundStyle(GNToken.danger.color) }
                Text("Add addresses you verified in Gmail under Settings → Accounts → Send mail as.")
                    .font(GNFont.hint).foregroundStyle(GNToken.text3.color).fixedSize(horizontal: false, vertical: true)
            }
            .padding(.horizontal, GNSpacing.m)
            .padding(.vertical, 10)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .task(id: account.id) { aliases = await admin.aliases(for: account.id) }
    }

    private func add() {
        let email = address.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !email.isEmpty, !saving else { return }
        if aliases.contains(where: { $0.email.caseInsensitiveCompare(email) == .orderedSame }) {
            problem = "This address is already in the list."
            return
        }
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        save(aliases + [EmailAddress(name: trimmed.isEmpty ? nil : trimmed, email: email)], clearsFields: true)
    }

    private func remove(_ alias: EmailAddress) {
        save(aliases.filter { $0.email != alias.email }, clearsFields: false)
    }

    private func save(_ list: [EmailAddress], clearsFields: Bool) {
        saving = true
        problem = nil
        Task {
            defer { saving = false }
            do {
                try await admin.setAliases(list, for: account.id)
                aliases = await admin.aliases(for: account.id)
                if clearsFields {
                    address = ""
                    name = ""
                }
            } catch AppServicesError.invalidAlias {
                problem = "Enter a valid email address, like name@example.com."
            } catch {
                problem = "Couldn’t save the alias. Try again."
            }
        }
    }
}
