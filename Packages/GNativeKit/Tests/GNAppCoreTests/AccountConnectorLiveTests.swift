import Foundation
import Testing

@testable import GNAppCore

/// Live check against Gmail, opt-in with `GN_LIVE_IMAP=1`. Reads the app password from the local secrets file (never printed) and only
/// ever logs in; nothing is read or written in the mailbox.
@Suite("AccountConnector live", .enabled(if: ProcessInfo.processInfo.environment["GN_LIVE_IMAP"] == "1"))
struct AccountConnectorLiveTests {
    private struct Secrets: Decodable { var accounts: [String: String] }

    private func credentials() throws -> (email: String, password: String) {
        let url = FileManager.default.homeDirectoryForCurrentUser.appending(path: "workspace/.secrets/gnative-test-app-passwords.json")
        let secrets = try JSONDecoder().decode(Secrets.self, from: Data(contentsOf: url))
        let entry = try #require(secrets.accounts.sorted { $0.key < $1.key }.first { $0.key.hasSuffix("@gmail.com") })
        return (entry.key, entry.value)
    }

    @Test("A valid app password verifies")
    func verifies() async throws {
        let (email, password) = try credentials()
        let started = ContinuousClock.now
        try await LiveAccountConnector().verify(email: email, password: password)
        print("live verify ok in \(ContinuousClock.now - started)")
    }

    @Test("A wrong password is reported as wrongPassword")
    func rejects() async throws {
        let (email, _) = try credentials()
        await #expect(throws: AccountConnectorError.wrongPassword) {
            try await LiveAccountConnector().verify(email: email, password: "aaaabbbbccccdddd")
        }
    }
}
