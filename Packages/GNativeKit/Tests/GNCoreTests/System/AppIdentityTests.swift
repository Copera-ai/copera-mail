import Foundation
@testable import GNCore
import Testing

@Suite("GNCore app identity") struct AppIdentityTests {
    @Test("the production bundle id keeps the stable contracts")
    func production() {
        let identity = AppIdentity(bundleIdentifier: "ai.copera.mail")
        #expect(!identity.isDebug)
        #expect(identity.dataFolderName == "Copera Mail")
        #expect(identity.keychainService == "ai.copera.mail")
        #expect(identity.aiKeychainService == "ai.copera.mail.ai")
    }

    @Test("the Debug bundle id gets its own folder and Keychain services")
    func debug() {
        let identity = AppIdentity(bundleIdentifier: "ai.copera.mail.debug")
        #expect(identity.isDebug)
        #expect(identity.dataFolderName == "Copera Mail Dev")
        #expect(identity.keychainService == "ai.copera.mail.debug")
        #expect(identity.aiKeychainService == "ai.copera.mail.debug.ai")
        #expect(identity.dataDirectory.lastPathComponent == "Copera Mail Dev")
    }

    @Test("no bundle, or a test runner, resolves to production")
    func unknown() {
        #expect(AppIdentity(bundleIdentifier: nil) == AppIdentity(bundleIdentifier: "ai.copera.mail"))
        #expect(AppIdentity(bundleIdentifier: "com.apple.dt.xctest.tool") == AppIdentity(bundleIdentifier: "ai.copera.mail"))
    }
}
