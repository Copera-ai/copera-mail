import Foundation
import Security
import Synchronization

/// Typed errors of the app-password credential stores.
public enum AppPasswordCredentialError: Error, Equatable {
    /// The stored item is not a valid `{version: 2, kind: "appPassword", password}` document.
    case corrupt
    /// The password is empty once its spaces are removed.
    case emptyPassword
    /// A Keychain call failed with this `OSStatus`.
    case keychain(OSStatus)
}

/// Where the app password of each account is kept. Calls are synchronous and may block (the Keychain can prompt).
public protocol AppPasswordCredentialStoring: Sendable {
    /// Stores the password (spaces removed) for the e-mail, replacing any previous one.
    func save(password: String, forEmail email: String) throws
    func load(forEmail email: String) throws -> String?
    /// Does not fail when the account has no entry.
    func delete(forEmail email: String) throws
}

/// The wire format and the normalization rules shared by every store.
public enum AppPasswordCredential {
    public static let formatVersion = 2
    public static let kind = "appPassword"
    /// The Keychain service shared by all accounts (contract: do not change).
    public static var keychainService: String { AppIdentity.current.keychainService }

    /// Account key: the e-mail without surrounding spaces, in lower case.
    public static func normalizedEmail(_ email: String) -> String {
        email.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
    }

    /// Google shows app passwords in groups ("abcd efgh ijkl mnop"): every whitespace character is removed.
    public static func normalizedPassword(_ password: String) -> String {
        String(password.unicodeScalars.filter { !$0.properties.isWhitespace })
    }

    private struct Wire: Codable {
        var version: Int
        var kind: String
        var password: String
    }

    public static func encode(password: String) throws -> Data {
        let normalized = normalizedPassword(password)
        guard !normalized.isEmpty else { throw AppPasswordCredentialError.emptyPassword }
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys]
        return try encoder.encode(Wire(version: formatVersion, kind: kind, password: normalized))
    }

    public static func decode(_ data: Data) throws -> String {
        guard let wire = try? JSONDecoder().decode(Wire.self, from: data),
              wire.version == formatVersion, wire.kind == kind, !wire.password.isEmpty else {
            throw AppPasswordCredentialError.corrupt
        }
        return wire.password
    }
}

/// The user's login keychain, generic-password items: service `ai.copera.mail`, account = normalized e-mail,
/// value `{version: 2, kind: "appPassword", password}`.
public struct AppPasswordCredentialStore: AppPasswordCredentialStoring {
    public let service: String

    public init(service: String = AppPasswordCredential.keychainService) {
        self.service = service
    }

    private func query(_ email: String) -> [String: Any] {
        [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: AppPasswordCredential.normalizedEmail(email),
        ]
    }

    public func save(password: String, forEmail email: String) throws {
        let data = try AppPasswordCredential.encode(password: password)
        let update = SecItemUpdate(query(email) as CFDictionary, [kSecValueData as String: data] as CFDictionary)
        switch update {
        case errSecSuccess:
            return
        case errSecItemNotFound:
            var item = query(email)
            item[kSecValueData as String] = data
            let status = SecItemAdd(item as CFDictionary, nil)
            guard status == errSecSuccess else { throw AppPasswordCredentialError.keychain(status) }
        default:
            throw AppPasswordCredentialError.keychain(update)
        }
    }

    public func load(forEmail email: String) throws -> String? {
        var request = query(email)
        request[kSecReturnData as String] = true
        request[kSecMatchLimit as String] = kSecMatchLimitOne
        var result: CFTypeRef?
        let status = SecItemCopyMatching(request as CFDictionary, &result)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let data = result as? Data else { throw AppPasswordCredentialError.keychain(status) }
        return try AppPasswordCredential.decode(data)
    }

    public func delete(forEmail email: String) throws {
        let status = SecItemDelete(query(email) as CFDictionary)
        guard status == errSecSuccess || status == errSecItemNotFound else { throw AppPasswordCredentialError.keychain(status) }
    }
}

/// Keeps everything in memory (tests and previews). Stores the encoded JSON, so the wire format is exercised too.
public final class InMemoryAppPasswordCredentialStore: AppPasswordCredentialStoring {
    private let items = Mutex<[String: Data]>([:])

    public init() {}

    public func save(password: String, forEmail email: String) throws {
        let data = try AppPasswordCredential.encode(password: password)
        items.withLock { $0[AppPasswordCredential.normalizedEmail(email)] = data }
    }

    public func load(forEmail email: String) throws -> String? {
        guard let data = items.withLock({ $0[AppPasswordCredential.normalizedEmail(email)] }) else { return nil }
        return try AppPasswordCredential.decode(data)
    }

    public func delete(forEmail email: String) throws {
        items.withLock { _ = $0.removeValue(forKey: AppPasswordCredential.normalizedEmail(email)) }
    }

    /// The raw JSON held for an account (tests check the format).
    public func rawValue(forEmail email: String) -> Data? {
        items.withLock { $0[AppPasswordCredential.normalizedEmail(email)] }
    }
}
