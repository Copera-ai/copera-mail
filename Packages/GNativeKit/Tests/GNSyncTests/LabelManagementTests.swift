import Foundation
import GNCore
@testable import GNImap
@testable import GNStore
@testable import GNSync
import Testing

@Suite("Label management and attachment flags in the sync engine") struct LabelManagementTests {
    private func userLabels(_ env: Env) async throws -> Set<String> {
        Set(try await env.store.labels(accountID: env.id).filter { $0.kind == .user }.map(\.id))
    }

    @Test func createAddsTheLabelOnTheServerAndInTheSidebar() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        env.seed(2)
        await env.cycle()
        let id = try await env.sync.createLabel(name: "Work/Reports")
        #expect(id == "Work/Reports")
        #expect(try await userLabels(env).contains("Work/Reports"))
        #expect(env.gmail.calls.contains("create Work/Reports"))
        let events = await env.log.events
        #expect(events.contains { $0.kind == .labelsChanged })
        // The next LIST agrees with the local row, so a cycle does not remove it.
        await env.cycle()
        #expect(try await userLabels(env).contains("Work/Reports"))
    }

    @Test func aRefusedCreateLeavesTheStoreAlone() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        env.seed(1)
        await env.cycle()
        await #expect(throws: IMAPMailboxError.alreadyExists) { try await env.sync.createLabel(name: "Receipts") }
        await #expect(throws: IMAPMailboxError.reserved) { try await env.sync.createLabel(name: "INBOX") }
        #expect(try await userLabels(env) == ["Receipts"])
    }

    @Test func renameMovesChildrenAndMessageLinksWithoutAResync() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        let first = env.gmail.addMessage(thread: "a01", labels: ["\\Inbox", "Work"])
        let second = env.gmail.addMessage(thread: "a02", labels: ["\\Inbox", "Work/Reports"])
        await env.cycle()
        try await env.sync.createLabel(name: "Work")
        try await env.sync.createLabel(name: "Work/Reports")
        let callsBefore = env.gmail.calls.count
        let renames = try await env.sync.renameLabel(id: "Work", to: "Jobs")
        #expect(renames == [LabelRename(from: "Work", to: "Jobs"), LabelRename(from: "Work/Reports", to: "Jobs/Reports")])
        let names = try await userLabels(env)
        #expect(names.isSuperset(of: ["Jobs", "Jobs/Reports"]))
        #expect(names.isDisjoint(with: ["Work", "Work/Reports"]))
        #expect(try await env.labels(of: first).contains("Jobs"))
        #expect(try await env.labels(of: second).contains("Jobs/Reports"))
        // One RENAME on the wire: no LIST, header fetch or sweep.
        #expect(Array(env.gmail.calls.dropFirst(callsBefore)) == ["rename Work Jobs"])
        #expect(try await env.store.threads(in: .label(env.id, "Jobs"), limit: 10).threads.map(\.id) == ["a01"])
    }

    @Test func renamingAMissingOrDuplicateLabelIsTyped() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        env.seed(1)
        await env.cycle()
        await #expect(throws: IMAPMailboxError.doesNotExist) { try await env.sync.renameLabel(id: "Nope", to: "Other") }
        _ = try await env.sync.createLabel(name: "Taken")
        await #expect(throws: IMAPMailboxError.alreadyExists) { try await env.sync.renameLabel(id: "Receipts", to: "Taken") }
        #expect(try await userLabels(env) == ["Receipts", "Taken"])
    }

    @Test func deleteRemovesTheLabelAndItsLinksButNotTheMessages() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        let message = env.gmail.addMessage(thread: "a01", labels: ["\\Inbox", "Receipts"])
        await env.cycle()
        #expect(try await env.labels(of: message).contains("Receipts"))
        try await env.sync.deleteLabel(id: "Receipts")
        #expect(try await userLabels(env).isEmpty)
        let labels = try await env.labels(of: message)
        #expect(!labels.contains("Receipts") && labels.contains(SystemLabel.inbox))
        #expect(env.gmail.calls.contains("delete Receipts"))
        #expect(await env.log.events.contains { $0.kind == .threadsChanged(["a01"]) })
    }

    @Test func theAttachmentFlagArrivesWithTheFirstHeaders() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        let withFile = env.gmail.addMessage(thread: "a01")
        env.gmail.addMessage(thread: "a02")
        let part = { (type: String, subtype: String) -> IMAPValue in
            .list([.string(Array(type.utf8)), .string(Array(subtype.utf8)), .list([.string(Array("NAME".utf8)), .string(Array("f.pdf".utf8))]),
                   .nilValue, .nilValue, .string(Array("BASE64".utf8)), .atom("9"), .nilValue,
                   .list([.string(Array("ATTACHMENT".utf8)), .nilValue]), .nilValue, .nilValue])
        }
        env.gmail.mutate(hex: withFile) {
            $0.structure = .list([FakeGmail.plainStructure, part("APPLICATION", "PDF"), .string(Array("MIXED".utf8))])
        }
        await env.cycle()
        let threads = try await env.inbox()
        #expect(threads.first { $0.id == "a01" }?.hasAttachments == true)
        #expect(threads.first { $0.id == "a02" }?.hasAttachments == false)
    }
}
