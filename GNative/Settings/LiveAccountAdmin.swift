import Foundation
import GNAppCore
import GNCore

/// The accounts' side of Settings over the app's real services (GNAppCore's `AppServices`). The services start after the window opens, so
/// they are read from the main window model on each call; before they exist (or when they could not start) every call says so.
@MainActor
final class LiveAccountAdmin: AccountAdmin {
    private let main: MainWindowModel

    init(main: MainWindowModel) { self.main = main }

    private func services() throws -> AppServices {
        guard let services = main.services else { throw AccountAdminError.notReady }
        return services
    }

    func cacheUsage() async -> [CacheUsageItem] {
        guard let services = try? services(), let usage = try? await services.cacheUsage() else { return [] }
        return usage.map { CacheUsageItem(accountID: $0.accountID, bytes: $0.totalBytes) }
    }

    func resetCache() async { try? await services().resetCache() }

    /// The favourites live in the preferences, which the panel resets itself.
    func resetFavorites() async {}

    func retryFailedActions() async { await (try? services())?.retryFailedActions() }

    func testNotification() async { await (try? services())?.postTestNotification() }

    func removeAccount(_ id: AccountID) async throws {
        try await services().removeAccount(id)
    }

    func aliases(for id: AccountID) async -> [EmailAddress] { await (try? services())?.aliases(account: id) ?? [] }

    func setAliases(_ aliases: [EmailAddress], for id: AccountID) async throws {
        try await services().setAliases(aliases, account: id)
    }
}

/// "Update app password" on the account page: the new password is verified against Gmail, stored, and the account syncs again.
@MainActor
protocol AppPasswordUpdating: AnyObject {
    func updateAppPassword(_ id: AccountID, password: String) async throws
}

extension LiveAccountAdmin: AppPasswordUpdating {
    /// `AppServices` verifies the password (`AccountConnectorError` on failure), stores the credential and restarts the account's sync.
    func updateAppPassword(_ id: AccountID, password: String) async throws {
        try await services().updateAppPassword(id, password: AppPasswordInput.normalized(password))
    }
}

enum AccountAdminError: Error {
    /// The services have not started (or could not).
    case notReady
}
