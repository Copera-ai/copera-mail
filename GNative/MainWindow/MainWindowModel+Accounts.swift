import GNCore

/// Adding an account and updating its app password: both go through windows that already exist.
extension MainWindowModel {
    /// The rail's +, the menu and the No Accounts screen: the onboarding's inbox step in its own window.
    func addAccount() { openAddInbox() }

    /// "Update app password" on an account whose login was refused: Settings opens on that account, which shows the form.
    func updateAppPassword(_ account: RailAccount) {
        SettingsRouter.show(scope: .account(account.id))
        openSettingsWindow()
    }
}
