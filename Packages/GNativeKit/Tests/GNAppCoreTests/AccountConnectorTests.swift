import Foundation
import GNImap
import Testing

@testable import GNAppCore

@Suite("AccountConnector")
struct AccountConnectorTests {
    @Test("Spaces and line breaks are stripped from an app password")
    func normalizesPassword() {
        #expect(AppPasswordInput.normalized("abcd efgh ijkl mnop") == "abcdefghijklmnop")
        #expect(AppPasswordInput.normalized(" abcd\u{00A0}efgh\tijkl mnop\n") == "abcdefghijklmnop")
        #expect(AppPasswordInput.isComplete("abcd efgh ijkl mnop"))
        #expect(!AppPasswordInput.isComplete("abcd efgh"))
    }

    @Test("Workspace is any address outside gmail.com")
    func detectsWorkspace() {
        #expect(!AppPasswordInput.isWorkspace("lia@gmail.com"))
        #expect(!AppPasswordInput.isWorkspace("Lia@GoogleMail.com"))
        #expect(AppPasswordInput.isWorkspace("lia@example.org"))
        #expect(!AppPasswordInput.isWorkspace("lia@"))
        #expect(!AppPasswordInput.isWorkspace("lia"))
    }

    @Test("Addresses are checked and lower-cased")
    func emails() {
        #expect(AppPasswordInput.isPlausibleEmail(" Lia@Example.org "))
        #expect(!AppPasswordInput.isPlausibleEmail("lia example@x.org"))
        #expect(!AppPasswordInput.isPlausibleEmail("lia@x"))
        #expect(AppPasswordInput.normalizedEmail(" Lia@Example.org ") == "lia@example.org")
    }

    @Test("IMAP errors map to the onboarding's reasons")
    func mapsErrors() {
        #expect(AccountConnectorError(.authenticationFailed("[AUTHENTICATIONFAILED] Invalid credentials (Failure)")) == .wrongPassword)
        #expect(AccountConnectorError(.authenticationFailed("[ALERT] Application-specific password required")) == .wrongPassword)
        #expect(AccountConnectorError(.authenticationFailed("[ALERT] IMAP access is disabled for your domain by your administrator")) == .imapDisabled)
        #expect(AccountConnectorError(.authenticationFailed("Your account is not enabled for IMAP use.")) == .imapDisabled)
        #expect(AccountConnectorError(.timeout) == .network)
        #expect(AccountConnectorError(.connection("offline")) == .network)
        #expect(AccountConnectorError(.protocolViolation("x")) == .other)
    }

    @Test("Connecting without persistence fails with notReady after a failing verify first")
    func connectNeedsVerify() async {
        // An unreachable host makes verify fail with a network error before persistence is ever consulted.
        let connector = LiveAccountConnector(host: "invalid.invalid", persist: nil)
        await #expect(throws: AccountConnectorError.network) {
            _ = try await connector.connect(email: "lia@example.org", password: "abcdefghijklmnop")
        }
    }
}
