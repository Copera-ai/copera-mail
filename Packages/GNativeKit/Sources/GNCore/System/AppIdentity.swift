import Foundation

/// Who the running app is: the one place that tells the production app from the Debug build ("Copera Mail Dev").
///
/// The Debug build has its own bundle id (`ai.copera.mail.debug`), so it must also have its own data folder and Keychain
/// services; otherwise running it would read, and prompt for, the installed app's items. The identity is derived from the
/// bundle id alone (set per configuration in project.yml). Anything without an app bundle, such as `swift test`, resolves to
/// the production values, which are the stable contracts.
public struct AppIdentity: Equatable, Sendable {
    /// The production bundle id (contract: do not change).
    public static let productionBundleIdentifier = "ai.copera.mail"
    /// The suffix project.yml adds to the bundle id in Debug.
    public static let debugSuffix = ".debug"

    public let bundleIdentifier: String
    /// True for the Debug build ("Copera Mail Dev").
    public let isDebug: Bool

    /// `bundleIdentifier` nil or unrelated (a test runner) means production.
    public init(bundleIdentifier: String?) {
        let isDebug = bundleIdentifier == Self.productionBundleIdentifier + Self.debugSuffix
        self.isDebug = isDebug
        self.bundleIdentifier = isDebug ? Self.productionBundleIdentifier + Self.debugSuffix : Self.productionBundleIdentifier
    }

    /// The identity of the running process.
    public static let current = AppIdentity(bundleIdentifier: Bundle.main.bundleIdentifier)

    /// The folder under `~/Library/Application Support`: `Copera Mail`, or `Copera Mail Dev` in Debug.
    public var dataFolderName: String { isDebug ? "Copera Mail Dev" : "Copera Mail" }

    /// The Keychain service of the app passwords: `ai.copera.mail`, or `ai.copera.mail.debug` in Debug.
    public var keychainService: String { bundleIdentifier }

    /// The Keychain service of the AI keys: `ai.copera.mail.ai`, or `ai.copera.mail.debug.ai` in Debug.
    public var aiKeychainService: String { bundleIdentifier + ".ai" }

    /// `~/Library/Application Support/<dataFolderName>`.
    public var dataDirectory: URL {
        URL.applicationSupportDirectory.appending(path: dataFolderName, directoryHint: .isDirectory)
    }
}
