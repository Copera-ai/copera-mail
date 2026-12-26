import Foundation
import GNCore
@testable import GNSearch
import GNStore
import Testing

@Suite("GNSearch: local + server merge")
struct RemoteSearchTests {
    @Test func serverOnlyMessagesAreStoredAndMergedNewestFirst() async throws {
        let remote = StubRemote { _ in
            [remoteRecord("t-remote", subject: "zeppelin proposal", from: "sender@example.test", daysAgo: 0.5),
             remoteRecord("t-local", subject: "zeppelin local", daysAgo: 5), remoteRecord("t-cached", subject: "unrelated words", daysAgo: 2)]
        }
        let harness = try await Harness(remoteA: remote)
        try await harness.put("t-local", daysAgo: 5, subject: "zeppelin local")
        try await harness.put("t-cached", daysAgo: 2, subject: "unrelated words") // cached, but the local index cannot find it

        let outcome = try await harness.search("zeppelin")
        #expect(outcome.threadIDs == ["t-remote", "t-cached", "t-local"])
        #expect(outcome.results.map(\.source) == [.remote, .remote, .local])
        #expect(outcome.remoteFailures.isEmpty)
        // It is in the store now.
        let stored = try #require(await harness.store.thread(accountID: harness.accountA.id, id: "t-remote"))
        #expect(stored.subject == "zeppelin proposal")
        #expect(stored.participants.first?.email == "sender@example.test")
    }

    @Test func sameThreadFromBothSourcesAppearsOnce() async throws {
        let remote = StubRemote { _ in [remoteRecord("t1", subject: "dup word", daysAgo: 1), remoteRecord("t2", subject: "dup word", daysAgo: 2)] }
        let harness = try await Harness(remoteA: remote)
        try await harness.put("t1", daysAgo: 1, subject: "dup word")
        try await harness.put("t2", daysAgo: 2, subject: "dup word")
        let outcome = try await harness.search("dup")
        #expect(outcome.threadIDs == ["t1", "t2"])
        #expect(outcome.results.allSatisfy { $0.source == .local })
    }

    @Test func remoteQueryCarriesTheScope() async throws {
        let remote = StubRemote()
        let harness = try await Harness(remoteA: remote)
        _ = try await harness.search("from:ana {a b}", mailbox: .inbox)
        _ = try await harness.search("in:sent invoice", mailbox: .inbox)
        _ = try await harness.search("invoice", mailbox: .allMail)
        #expect(remote.queries == ["from:ana (a OR b) in:inbox", "in:sent invoice", "invoice"])
        #expect(remote.limits.first == 25)
    }

    @Test func serverFailureKeepsTheLocalAnswer() async throws {
        let harness = try await Harness(remoteA: StubRemote { _ in throw RemoteRefused() })
        try await harness.put("t1", daysAgo: 1, subject: "survivor")
        let outcome = try await harness.search("survivor")
        #expect(outcome.threadIDs == ["t1"])
        #expect(outcome.remoteFailures.keys.contains(harness.accountA.id))
    }

    @Test func unifiedSearchAsksEachAccountAndSkipsAccountsWithoutServer() async throws {
        let remoteB = StubRemote { _ in [remoteRecord("b-remote", subject: "shared topic", from: "x@example.test", daysAgo: 0.2)] }
        let harness = try await Harness(remoteA: StubRemote(), remoteB: remoteB)
        try await harness.put("a1", daysAgo: 3, subject: "shared topic")
        let outcome = try await harness.search("shared", accounts: .all)
        #expect(outcome.threadIDs == ["b-remote", "a1"])
        #expect(outcome.results.map(\.thread.accountID) == [harness.accountB.id, harness.accountA.id])
        #expect(harness.remoteA?.queries.count == 1)
        #expect(harness.remoteB?.queries.count == 1)
    }

    @Test func accountScopeNeverAsksTheOtherAccount() async throws {
        let harness = try await Harness(remoteA: StubRemote(), remoteB: StubRemote())
        _ = try await harness.search("anything", accounts: .account(harness.accountA.id))
        #expect(harness.remoteA?.queries.count == 1)
        #expect(harness.remoteB?.queries.isEmpty == true)
    }

    @Test func emptyQueryAsksNobody() async throws {
        let remote = StubRemote { _ in [remoteRecord("x", subject: "x")] }
        let harness = try await Harness(remoteA: remote)
        let outcome = try await harness.search("   ")
        #expect(outcome.results.isEmpty && remote.queries.isEmpty)
    }

    @Test func localAnswerIsDeliveredBeforeTheServerAnswers() async throws {
        let harness = try await Harness(remoteA: StubRemote(delay: .milliseconds(100)))
        try await harness.put("t1", daysAgo: 1, subject: "early bird")
        let partial = Box<[String]>()
        let outcome = try await harness.service.search("early", scope: SearchScope(accounts: .account(harness.accountA.id))) { local in
            await partial.set(local.threadIDs)
        }
        #expect(await partial.value == ["t1"])
        #expect(outcome.threadIDs == ["t1"])
    }
}

actor Box<Value: Sendable> {
    private(set) var value: Value?
    func set(_ newValue: Value) { value = newValue }
}

@Suite("GNSearch: Narrow it down and highlighting")
struct NarrowTests {
    @Test func suggestsTheTopSenderAttachmentAndLabelUpToThree() async throws {
        let harness = try await Harness()
        try await harness.store.replaceLabels(
            accountID: harness.accountA.id,
            labels: [
                Label(id: "L1", accountID: harness.accountA.id, name: "Work Stuff"),
                Label(id: "INBOX", accountID: harness.accountA.id, name: "INBOX", kind: .system)
            ]
        )
        let pdf = [Attachment(partID: "1", filename: "a.pdf", size: 1)]
        try await harness.put("1", daysAgo: 1, labels: ["INBOX", "L1", "UNREAD"], subject: "budget", from: "boss@example.test", attachments: pdf)
        try await harness.put("2", daysAgo: 2, labels: ["INBOX"], subject: "budget", from: "boss@example.test")
        try await harness.put("3", daysAgo: 3, labels: ["INBOX"], subject: "budget", from: "other@example.test")
        let outcome = try await harness.search("budget")
        #expect(outcome.suggestions.map(\.operatorText) == ["from:boss@example.test", "has:attachment", "label:work-stuff"])
        #expect(outcome.suggestions.map(\.kind) == [.sender, .attachment, .label])
        #expect(outcome.suggestions[0].matchCount == 2 && outcome.suggestions[0].title == "Boss Test")
        #expect(outcome.suggestions[0].applied(to: "budget") == "budget from:boss@example.test")
    }

    @Test func doesNotSuggestOperatorsAlreadyInTheQuery() async throws {
        let harness = try await Harness()
        let pdf = [Attachment(partID: "1", filename: "a.pdf", size: 1)]
        try await harness.put("1", daysAgo: 1, subject: "budget", from: "boss@example.test", attachments: pdf)
        try await harness.put("2", daysAgo: 2, labels: ["INBOX", "UNREAD"], subject: "budget", from: "boss@example.test")
        let outcome = try await harness.search("budget from:boss has:attachment")
        #expect(outcome.suggestions.map(\.kind) == [])
        let single = try await harness.search("budget from:boss")
        #expect(single.suggestions.map(\.kind) == [.attachment, .unread])
    }

    @Test func noSuggestionsForASingleResult() async throws {
        let harness = try await Harness()
        try await harness.put("1", daysAgo: 1, subject: "lonely")
        #expect(try await harness.search("lonely").suggestions.isEmpty)
    }

    @Test func highlightTermsAreThePositiveText() {
        let terms = QueryParser.parse("budget \"final draft\" -spam subject:Review from:ana has:attachment +exact Budget").expression.highlightTerms
        #expect(terms == ["budget", "final draft", "Review", "exact"])
        #expect(QueryParser.parse("-(a b)").expression.highlightTerms.isEmpty)
    }

    @Test func highlighterIgnoresCaseAndAccentsAndMergesOverlaps() {
        let text = "Reunião de Orçamento: reuniao final"
        let ranges = SearchHighlighter.ranges(of: ["reuniao", "ORCAMENTO", "uni"], in: text)
        #expect(ranges.map { String(text[$0]) } == ["Reunião", "Orçamento", "reuniao"])
        #expect(SearchHighlighter.ranges(of: ["zzz", ""], in: text).isEmpty)
    }
}
