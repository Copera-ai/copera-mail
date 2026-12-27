import AppKit
import Foundation
import GNAI
import GNAppCore
import GNCore
import GNStore

/// Signatures and templates in the local store. Errors are logged by kind only (never content) and leave the list as it was.
@MainActor
final class StoreLibrary: SettingsLibrary {
    private let store: MailStore

    init(store: MailStore) { self.store = store }

    func signatures() async -> [Signature] { (try? await store.signatures()) ?? [] }
    func save(_ signature: Signature) async { try? await store.save(signature: signature) }
    func deleteSignature(id: String) async { try? await store.deleteSignature(id: id) }
    func templates() async -> [Template] { (try? await store.templates()) ?? [] }
    func save(_ template: Template) async { try? await store.save(template: template) }
    func deleteTemplate(id: String) async { try? await store.deleteTemplate(id: id) }
}

/// The accounts' side of Settings over fictional data (the app runs on fixtures until SW-33 wires the services).
@MainActor
final class FixtureAccountAdmin: AccountAdmin {
    private(set) var removed: [AccountID] = []
    private(set) var log: [String] = []

    init() {}

    func cacheUsage() async -> [CacheUsageItem] {
        [
            CacheUsageItem(accountID: AccountID("fixture-personal"), bytes: 900_000_000),
            CacheUsageItem(accountID: AccountID("fixture-nodo"), bytes: 700_000_000),
            CacheUsageItem(accountID: AccountID("fixture-atelier"), bytes: 200_000_000),
        ]
    }

    func resetCache() async { log.append("resetCache") }
    func resetFavorites() async { log.append("resetFavorites") }
    func retryFailedActions() async { log.append("retryFailedActions") }
    func testNotification() async { log.append("testNotification") }
    func removeAccount(_ id: AccountID) async throws { removed.append(id) }
    /// Mailbox numbers per account (fictional; the capture shows one download in flight and one finished).
    var summaries: [AccountID: AccountMailboxSummary] = [
        AccountID("fixture-nodo"): AccountMailboxSummary(
            allMailMessages: 44_904, inboxMessages: 12_480, inboxUnread: 1_284, downloadedMessages: 4_200,
            download: .init(done: 4_200, total: 44_904), lastSync: Date().addingTimeInterval(-120), storageBytes: 700_000_000
        ),
        AccountID("fixture-personal"): AccountMailboxSummary(
            allMailMessages: 8_120, inboxMessages: 640, inboxUnread: 12, downloadedMessages: 8_120,
            lastSync: Date().addingTimeInterval(-30), storageBytes: 900_000_000
        ),
    ]
    func mailboxSummary(for id: AccountID, includeStorage: Bool) async -> AccountMailboxSummary? { summaries[id] }
    func mailboxUpdates(for id: AccountID) -> AsyncStream<Void> { AsyncStream { $0.finish() } }
    /// Aliases per account, in memory (the capture seeds them).
    var aliasList: [AccountID: [EmailAddress]] = [:]
    func aliases(for id: AccountID) async -> [EmailAddress] { aliasList[id] ?? [] }
    func setAliases(_ aliases: [EmailAddress], for id: AccountID) async throws {
        guard aliases.allSatisfy({ $0.email.contains("@") }) else { throw AppServicesError.invalidAlias }
        aliasList[id] = aliases
    }
    func updateAppPassword(_ id: AccountID, password: String) async throws { log.append("updateAppPassword") }
}

extension FixtureAccountAdmin: AppPasswordUpdating {}

/// AI configuration over the real Keychain and CLI detection (GNAI). Nothing is sent anywhere except by `testConnection`, which the user
/// starts, and which sends the one-word probe of GNAI.
@MainActor
final class LiveAISettings: AISettings {
    private let keys: any APIKeyStore
    private let search: AgentSearch
    private let catalog = ModelCatalog()

    init(keys: any APIKeyStore = KeychainAPIKeyStore(), search: AgentSearch = .shared) {
        self.keys = keys
        self.search = search
    }

    private static func keyID(_ provider: GNCore.AIProvider) -> String? {
        switch provider {
        case .anthropic: AIProviderFactory.anthropicID
        case .openai: AIProviderFactory.openAIID
        case .openAICompatible: AIProviderFactory.openAICompatibleID
        case .google, .localAgent, .claudeCode, .codex: nil
        }
    }

    func cliInfo() async -> [CLIInfo] {
        await LocalAgents.inspect(search: search).map { report in
            let tool: CLITool = report.kind == .claude ? .claude : .codex
            let state: CLIInfo.State = switch report.state {
            case .ready: .ready
            case .notSignedIn: .notSignedIn
            case .notFound: .notFound
            case .manualPathInvalid, .failedToRun: .problem
            }
            return CLIInfo(tool: tool, state: state, path: report.path?.path, detail: report.describe())
        }
    }

    func locate(_ tool: CLITool, path: URL?) async {
        await search.setManualPath(tool == .claude ? .claude : .codex, path)
    }

    func hasKey(_ provider: GNCore.AIProvider) -> Bool {
        guard let id = Self.keyID(provider) else { return false }
        return (try? keys.load(id)) != nil
    }

    func saveKey(_ key: String, for provider: GNCore.AIProvider) throws {
        guard let id = Self.keyID(provider) else { return }
        try keys.save(APIKey(key.trimmingCharacters(in: .whitespacesAndNewlines)), for: id)
    }

    func removeKey(for provider: GNCore.AIProvider) throws {
        guard let id = Self.keyID(provider) else { return }
        try keys.delete(id)
    }

    func models(for preferences: AIPreferences) async -> [ModelOption] {
        let kind: ProviderKind
        switch preferences.provider {
        case .anthropic: kind = .anthropic
        case .openai: kind = .openAI
        case .openAICompatible: kind = .openAICompatible
        case .claudeCode: kind = .claudeCLI
        case .codex: kind = .codexCLI
        case .google, .localAgent: return [ModelOption(id: "", title: "Default")]
        }
        let key = Self.keyID(preferences.provider).flatMap { try? keys.load($0) }
        let list = await catalog.models(ListConfig(kind: kind, baseURL: preferences.compatibleBaseURL, apiKey: key))
        return [ModelOption(id: "", title: "Default")] + list.models.filter { !$0.id.isEmpty }.map { ModelOption(id: $0.id, title: $0.displayName) }
    }

    private func choice(_ preferences: AIPreferences) -> AIProviderChoice {
        let model = preferences.model.isEmpty ? nil : preferences.model
        switch preferences.provider {
        case .anthropic: return .anthropic(model: model, shortModel: nil)
        case .openai: return .openAI(model: model, shortModel: nil)
        case .openAICompatible: return .openAICompatible(baseURL: preferences.compatibleBaseURL, model: preferences.model)
        case .claudeCode: return .claudeCLI(model: model, shortModel: nil)
        case .codex: return .codexCLI(model: model)
        case .google, .localAgent: return .none
        }
    }

    func testConnection(_ preferences: AIPreferences) async -> ConnectionResult {
        let started = ContinuousClock.now
        do {
            guard let provider = try await AIProviderFactory.make(
                choice(preferences), keys: keys, search: search, agent: LiveAIComposeService.agentOptions(preferences)
            ) else {
                return .failed(preferences.provider == .claudeCode || preferences.provider == .codex ? "The tool was not found." : "No key saved.")
            }
            let model = try await provider.test()
            let elapsed = ContinuousClock.now - started
            let seconds = Double(elapsed.components.seconds) + Double(elapsed.components.attoseconds) / 1e18
            return .ok(model: model, seconds: seconds)
        } catch {
            return .failed(error.description)
        }
    }
}

/// AI configuration over fictional data.
@MainActor
final class FixtureAISettings: AISettings {
    var claudeReady = true
    private var savedKeys: Set<String> = []
    var result = ConnectionResult.ok(model: "claude-sonnet-5-5", seconds: 1.2)

    func cliInfo() async -> [CLIInfo] {
        [
            CLIInfo(tool: .claude, state: claudeReady ? .ready : .notFound, path: claudeReady ? "/opt/homebrew/bin/claude" : nil, detail: ""),
            CLIInfo(tool: .codex, state: .notFound, path: nil, detail: "codex wasn’t found."),
        ]
    }

    func locate(_ tool: CLITool, path: URL?) async {}
    func hasKey(_ provider: GNCore.AIProvider) -> Bool { savedKeys.contains(provider.rawValue) }
    func saveKey(_ key: String, for provider: GNCore.AIProvider) throws { savedKeys.insert(provider.rawValue) }
    func removeKey(for provider: GNCore.AIProvider) throws { savedKeys.remove(provider.rawValue) }

    func models(for preferences: AIPreferences) async -> [ModelOption] {
        [ModelOption(id: "", title: "Default"), ModelOption(id: "claude-sonnet-5-5", title: "Claude Sonnet 5.5"), ModelOption(id: "claude-opus-5-5",
            title: "Claude Opus 5.5")]
    }

    func testConnection(_ preferences: AIPreferences) async -> ConnectionResult { result }
}
