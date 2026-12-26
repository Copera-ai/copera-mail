import Foundation
import GNCore
import Testing

@Suite("GNCore: app password credentials")
struct AppPasswordCredentialTests {
    @Test func passwordsLoseTheirSpacesAndEmailsAreNormalized() throws {
        let store = InMemoryAppPasswordCredentialStore()
        try store.save(password: "abcd efgh\tijkl mnop ", forEmail: "  Alice@Example.TEST ")
        #expect(try store.load(forEmail: "alice@example.test") == "abcdefghijklmnop")
        #expect(try store.load(forEmail: "bob@example.test") == nil)
    }

    @Test func wireFormatIsVersion2AppPassword() throws {
        let store = InMemoryAppPasswordCredentialStore()
        try store.save(password: "pw pw", forEmail: "alice@example.test")
        let raw = try #require(store.rawValue(forEmail: "alice@example.test"))
        let object = try #require(try JSONSerialization.jsonObject(with: raw) as? [String: Any])
        #expect(object["version"] as? Int == 2)
        #expect(object["kind"] as? String == "appPassword")
        #expect(object["password"] as? String == "pwpw")
        #expect(object.count == 3)
    }

    @Test func emptyPasswordsAreRejectedAndDeleteIsIdempotent() throws {
        let store = InMemoryAppPasswordCredentialStore()
        #expect(throws: AppPasswordCredentialError.emptyPassword) { try store.save(password: "  \n", forEmail: "a@example.test") }
        try store.save(password: "x", forEmail: "a@example.test")
        try store.delete(forEmail: "A@example.test")
        try store.delete(forEmail: "a@example.test")
        #expect(try store.load(forEmail: "a@example.test") == nil)
    }

    @Test func foreignDocumentsAreCorrupt() {
        #expect(throws: AppPasswordCredentialError.corrupt) { try AppPasswordCredential.decode(Data(#"{"version":1,"refresh_token":"x"}"#.utf8)) }
        #expect(throws: AppPasswordCredentialError.corrupt) { try AppPasswordCredential.decode(Data(#"{"version":2,"kind":"token","password":"x"}"#.utf8)) }
    }

    @Test func keychainServiceIsTheStableContract() {
        #expect(AppPasswordCredentialStore().service == "dev.christiancuri.gnative")
    }
}
