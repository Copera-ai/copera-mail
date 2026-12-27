import Foundation
import GNCore

/// What one account takes on this Mac.
struct CacheUsageItem: Hashable {
    var accountID: AccountID
    var bytes: Int64
}

/// The local library: signatures and templates (GNStore).
@MainActor
protocol SettingsLibrary: AnyObject {
    func signatures() async -> [Signature]
    func save(_ signature: Signature) async
    func deleteSignature(id: String) async
    func templates() async -> [Template]
    func save(_ template: Template) async
    func deleteTemplate(id: String) async
}

/// What Settings asks of the accounts: labels, the cache and maintenance.
/// The live implementation is `LiveAccountAdmin` over GNAppCore's `AppServices`; the fixture (`FixtureAccountAdmin`) answers the captures
/// and `GN_FIXTURES=1`.
@MainActor
protocol AccountAdmin: AnyObject {
    func cacheUsage() async -> [CacheUsageItem]
    func resetCache() async
    func resetFavorites() async
    func retryFailedActions() async
    func testNotification() async
    func removeAccount(_ id: AccountID) async throws
    /// The account's mailbox numbers for its page (server totals, download in flight, last sync); `nil` when they cannot be read.
    /// `includeStorage` also measures the cached bodies and attachments.
    func mailboxSummary(for id: AccountID, includeStorage: Bool) async -> AccountMailboxSummary?
    /// Fires when something about the account's mailbox moved (a count, a download batch, a sync).
    func mailboxUpdates(for id: AccountID) -> AsyncStream<Void>
    /// The account's "Send mail as" aliases (the account's own address is not in the list).
    func aliases(for id: AccountID) async -> [EmailAddress]
    /// Replaces the account's aliases; throws `AppServicesError.invalidAlias` for an entry that is not an address.
    func setAliases(_ aliases: [EmailAddress], for id: AccountID) async throws
}

enum CLITool: Hashable, CaseIterable {
    case claude, codex

    var title: String {
        switch self {
        case .claude: "Claude"
        case .codex: "Codex"
        }
    }
}

/// What the search found about a command-line tool.
struct CLIInfo: Hashable {
    enum State: Hashable { case ready, notSignedIn, notFound, problem }
    var tool: CLITool
    var state: State
    var path: String?
    /// A sentence that says what is wrong (for tooltips and the accessibility label).
    var detail: String
}

struct ModelOption: Hashable {
    /// Empty is the provider's default.
    var id: String
    var title: String
}

enum ConnectionResult: Hashable {
    case idle
    case testing
    case ok(model: String, seconds: Double)
    case failed(String)
}

/// AI configuration backed by the Keychain and the CLIs.
@MainActor
protocol AISettings: AnyObject {
    func cliInfo() async -> [CLIInfo]
    func locate(_ tool: CLITool, path: URL?) async
    func hasKey(_ provider: GNCore.AIProvider) -> Bool
    func saveKey(_ key: String, for provider: GNCore.AIProvider) throws
    func removeKey(for provider: GNCore.AIProvider) throws
    func models(for preferences: AIPreferences) async -> [ModelOption]
    func testConnection(_ preferences: AIPreferences) async -> ConnectionResult
}

/// Everything Settings talks to besides the preferences and the colours.
@MainActor
struct SettingsServices {
    var library: any SettingsLibrary
    var accounts: any AccountAdmin
    var ai: any AISettings
}
