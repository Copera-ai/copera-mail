import Foundation
import GNCore
@testable import GNStore
import Testing

@Suite("GNStore: message count per account")
struct MessageCountTests {
    @Test func countsOnlyTheAccountsOwnHeaders() async throws {
        let fixture = try await Fixture()
        #expect(try await fixture.store.messageCount(accountID: fixture.accountA.id) == 0)
        try await fixture.put("a1", day: 1)
        try await fixture.put("a2", day: 2)
        try await fixture.put("b1", account: fixture.accountB.id, day: 1)
        #expect(try await fixture.store.messageCount(accountID: fixture.accountA.id) == 2)
        #expect(try await fixture.store.messageCount(accountID: fixture.accountB.id) == 1)
    }
}
