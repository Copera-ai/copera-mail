import Foundation
@testable import GNAppCore
import GNCore
import GNImap
import GNMime
import GNStore
import Testing

@Suite(.serialized) struct AppServicesLabelsAndAliasesTests {
    private func userLabels(_ harness: Harness, _ account: AccountID) async -> Set<String> {
        Set(await harness.services.userLabelNames(account: account))
    }

    @Test func labelsAreCreatedRenamedAndDeletedThroughTheServices() async throws {
        let harness = try Harness(emails: ["alice@example.test"])
        let account = try await harness.add("alice@example.test", inbox: 1)
        let id = try await harness.services.createLabel(name: "Reports", parent: "Receipts", account: account.id)
        #expect(id == "Receipts/Reports")
        #expect(await userLabels(harness, account.id) == ["Receipts", "Receipts/Reports"])
        harness.preferences.setFavorite(true, label: "Receipts", account: account.id)

        try await harness.services.renameLabel(id: "Receipts", to: "Bills", account: account.id)
        #expect(await userLabels(harness, account.id) == ["Bills", "Bills/Reports"])
        #expect(harness.preferences.isFavorite(label: "Bills", account: account.id))
        #expect(!harness.preferences.isFavorite(label: "Receipts", account: account.id))

        try await harness.services.deleteLabel(id: "Bills/Reports", account: account.id)
        #expect(await userLabels(harness, account.id) == ["Bills"])
    }

    @Test func refusalsAreTypedAndWorded() async throws {
        let harness = try Harness(emails: ["alice@example.test"])
        let account = try await harness.add("alice@example.test", inbox: 1)
        await #expect(throws: LabelNameError.alreadyExists) { try await harness.services.createLabel(name: "receipts", account: account.id) }
        await #expect(throws: LabelNameError.reserved) { try await harness.services.createLabel(name: "Trash", account: account.id) }
        await #expect(throws: IMAPMailboxError.doesNotExist) { try await harness.services.deleteLabel(id: "Ghost", account: account.id) }
        #expect(labelErrorMessage(LabelNameError.alreadyExists) == "A label with this name already exists.")
        #expect(labelErrorMessage(IMAPMailboxError.alreadyExists) == "A label with this name already exists.")
        #expect(labelErrorMessage(IMAPMailboxError.reserved).contains("Gmail"))
        #expect(!labelErrorMessage(IMAPMailboxError.imap(.timeout)).isEmpty)
    }

    @Test func aliasesAreStoredCleanedAndNeverIncludeTheAccountAddress() async throws {
        let harness = try Harness(emails: ["alice@example.test"])
        let account = try await harness.add("alice@example.test")
        try await harness.services.setAliases([
            EmailAddress(name: " Sales ", email: "sales@example.test"), EmailAddress(email: ""),
            EmailAddress(email: "ALICE@example.test"), EmailAddress(email: "sales@example.test"),
        ], account: account.id)
        let stored = await harness.services.aliases(account: account.id)
        #expect(stored.map(\.email) == ["sales@example.test"] && stored.first?.name == "Sales")
        await #expect(throws: AppServicesError.invalidAlias) {
            try await harness.services.setAliases([EmailAddress(email: "not an address")], account: account.id)
        }
        #expect(await harness.services.aliases(account: account.id).count == 1)
    }

    @Test func aMessageFromAnAliasKeepsTheAccountAddressInTheEnvelope() async throws {
        let harness = try Harness(emails: ["alice@example.test"])
        let account = try await harness.add("alice@example.test", inbox: 1)
        try await harness.services.setAliases([EmailAddress(name: "Sales Desk", email: "sales@example.test")], account: account.id)
        let message = ComposedMessage(
            from: EmailAddress(email: "Sales@Example.test"), to: [EmailAddress(email: "dana@example.test")], subject: "Hi", html: "<div>Hi</div>",
            text: "Hi", draftID: "d-alias"
        )
        let sent = try await harness.services.queueSend(message, account: account.id, undoDelay: 0)
        #expect(await eventually { (try? await harness.store.send(id: sent.id))?.state == .sent })
        let delivered = try #require(harness.gmail("alice@example.test").sentMessages.first)
        #expect(delivered.sender == "alice@example.test")
        let from = try #require(MessageHeaderEditor.value([UInt8](delivered.data), name: "From"))
        #expect(from.contains("sales@example.test") && from.contains("Sales Desk"))
        #expect(!from.contains("alice@example.test"))
    }

    @Test func anUnknownFromFallsBackToTheAccountAddress() async throws {
        let harness = try Harness(emails: ["alice@example.test"])
        let account = try await harness.add("alice@example.test", inbox: 1)
        let message = ComposedMessage(
            from: EmailAddress(name: "Someone", email: "stranger@example.test"), to: [EmailAddress(email: "dana@example.test")], subject: "Hi",
            html: "<div>Hi</div>", text: "Hi", draftID: "d-stranger"
        )
        let sent = try await harness.services.queueSend(message, account: account.id, undoDelay: 0)
        #expect(await eventually { (try? await harness.store.send(id: sent.id))?.state == .sent })
        let delivered = try #require(harness.gmail("alice@example.test").sentMessages.first)
        let from = try #require(MessageHeaderEditor.value([UInt8](delivered.data), name: "From"))
        #expect(from.contains("alice@example.test") && !from.contains("stranger@example.test"))
    }
}
