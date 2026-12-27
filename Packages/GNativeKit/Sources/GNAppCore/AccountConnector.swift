import Foundation
import GNCore
import GNImap

/// Why connecting an account with an app password failed, in the terms the onboarding explains to the user.
public enum AccountConnectorError: Error, Sendable, Equatable {
    /// Google refused the login: most likely the password is not an app password, or it was revoked.
    case wrongPassword
    /// IMAP is turned off for the account or blocked by the Workspace admin.
    case imapDisabled
    /// Could not reach Google in time.
    case network
    /// The login worked but the app could not store the account yet (the sync engine is not connected).
    case notReady
    /// Anything else the server said.
    case other

    /// Maps the typed IMAP error of a LOGIN attempt. Only the server's wording is inspected; it is never logged.
    public init(_ error: IMAPError) {
        switch error {
        case let .authenticationFailed(text), let .commandFailed(_, text):
            self = Self.classify(text)
        case .connection, .timeout:
            self = .network
        case .protocolViolation:
            self = .other
        }
    }

    private static func classify(_ text: String) -> Self {
        let lower = text.lowercased()
        let mentionsIMAP = lower.contains("imap")
        let blocked = ["disabled", "not enabled", "not allowed", "administrator", "admin"].contains { lower.contains($0) }
        if mentionsIMAP && blocked { return .imapDisabled }
        return .wrongPassword
    }
}

/// Checks an app password against Gmail and, once the sync engine takes over, turns it into an account.
public protocol AccountConnector: Sendable {
    /// Opens IMAP, logs in and logs out again. Throws only `AccountConnectorError`.
    func verify(email: String, password: String) async throws(AccountConnectorError)
    /// Verifies, then stores the credential and adds the account.
    func connect(email: String, password: String) async throws -> Account
}

public enum AppPasswordInput {
    /// Google shows the 16 letters in groups of four with spaces; the login wants them without. Keeps only
    /// letters and decimal digits, so invisible characters a copy can carry (zero-width space, BOM, bidi
    /// marks, soft hyphen, control characters) and all whitespace are dropped. Case is preserved.
    public static func normalized(_ password: String) -> String {
        String(String.UnicodeScalarView(password.unicodeScalars.filter(isLetterOrDigit)))
    }

    private static func isLetterOrDigit(_ scalar: Unicode.Scalar) -> Bool {
        switch scalar.properties.generalCategory {
        case .uppercaseLetter, .lowercaseLetter, .titlecaseLetter, .modifierLetter, .otherLetter, .decimalNumber:
            true
        default:
            false
        }
    }

    /// A password is ready to try once it has 16 letters after the spaces are stripped.
    public static func isComplete(_ password: String) -> Bool { normalized(password).count == 16 }

    public static func normalizedEmail(_ email: String) -> String {
        email.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
    }

    /// A plausible address: one @, a dot in the domain, no spaces.
    public static func isPlausibleEmail(_ email: String) -> Bool {
        let value = normalizedEmail(email)
        let parts = value.split(separator: "@", omittingEmptySubsequences: false)
        guard parts.count == 2, !parts[0].isEmpty, !value.contains(" ") else { return false }
        let domain = parts[1]
        return domain.contains(".") && !domain.hasPrefix(".") && !domain.hasSuffix(".")
    }

    /// Google Workspace (a custom domain) as opposed to a personal Gmail address.
    public static func isWorkspace(_ email: String) -> Bool {
        guard isPlausibleEmail(email), let domain = normalizedEmail(email).split(separator: "@").last else { return false }
        return domain != "gmail.com" && domain != "googlemail.com"
    }
}

/// The live connector: IMAP LOGIN against Gmail to verify; the persistence is injected by `AppServices`.
public struct LiveAccountConnector: AccountConnector {
    public typealias Persist = @Sendable (_ email: String, _ password: String) async throws -> Account

    private let host: String
    private let persist: Persist?

    public init(host: String = "imap.gmail.com", persist: Persist? = nil) {
        self.host = host
        self.persist = persist
    }

    public func verify(email: String, password: String) async throws(AccountConnectorError) {
        let connection = IMAPConnection(host: host)
        do {
            try await connection.connect()
            try await connection.login(user: AppPasswordInput.normalizedEmail(email), password: AppPasswordInput.normalized(password))
        } catch {
            await connection.close()
            throw AccountConnectorError(error)
        }
        await connection.logout()
    }

    public func connect(email: String, password: String) async throws -> Account {
        try await verify(email: email, password: password)
        guard let persist else { throw AccountConnectorError.notReady }
        return try await persist(AppPasswordInput.normalizedEmail(email), AppPasswordInput.normalized(password))
    }
}
