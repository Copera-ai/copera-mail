import Foundation
import GNCore
import GNSearch
import GNStore
import Synchronization

/// A fake server search: answers the records `answer` returns (after `delay`) and remembers every query it was asked.
final class StubRemote: RemoteMessageSearching {
    typealias Answer = @Sendable (_ query: String) throws -> [MessageHeaderRecord]

    private let answer: Answer
    private let delay: Duration
    private let asked = Mutex<[(query: String, limit: Int)]>([])

    init(delay: Duration = .zero, answer: @escaping Answer = { _ in [] }) {
        self.answer = answer
        self.delay = delay
    }

    var queries: [String] { asked.withLock { $0.map(\.query) } }
    var limits: [Int] { asked.withLock { $0.map(\.limit) } }

    func searchRemote(query: String, limit: Int) async throws -> [MessageHeaderRecord] {
        asked.withLock { $0.append((query, limit)) }
        if delay > .zero { try await Task.sleep(for: delay) }
        return try answer(query)
    }
}

struct RemoteRefused: Error {}

/// A header record as the server search returns it.
func remoteRecord(
    _ id: String, subject: String, from: String = "sender@example.test", daysAgo: Double = 0.5, labels: [String] = ["INBOX"]
) -> MessageHeaderRecord {
    MessageHeaderRecord(
        allmailUID: nil, messageID: "m-\(id)", threadID: id, internalDate: Date(timeIntervalSince1970: 1_700_000_000 - daysAgo * 86_400),
        sizeEstimate: 500, subject: subject, from: EmailAddress(name: "Remote Sender", email: from), to: [EmailAddress(email: "alice@example.test")],
        labelIDs: labels
    )
}

/// Two fictitious accounts, a throwaway store and one stub server per account.
struct Harness {
    let store: MailStore
    let accountA = Account(id: AccountID("acc-a"), email: "alice@example.test", name: "Alice Test", position: 0)
    let accountB = Account(id: AccountID("acc-b"), email: "bob@example.test", name: "Bob Test", position: 1)
    let remoteA: StubRemote?
    let remoteB: StubRemote?
    let service: SearchService
    let now = Date(timeIntervalSince1970: 1_700_000_000)

    /// `remoteA`/`remoteB`: the server search of each account. `nil` means no server (local only).
    init(remoteA: StubRemote? = nil, remoteB: StubRemote? = nil) async throws {
        store = try MailStore.inMemory()
        try await store.save(account: accountA)
        try await store.save(account: accountB)
        self.remoteA = remoteA
        self.remoteB = remoteB
        var remotes: [AccountID: any RemoteMessageSearching] = [:]
        if let remoteA { remotes[accountA.id] = remoteA }
        if let remoteB { remotes[accountB.id] = remoteB }
        let reference = now
        service = SearchService(store: store, remotes: remotes, now: { reference })
    }

    /// `daysAgo` counts back from `now`.
    func date(daysAgo: Double) -> Date {
        now.addingTimeInterval(-daysAgo * 86_400)
    }

    @discardableResult
    func put(
        _ id: String,
        account: AccountID? = nil,
        daysAgo: Double = 1,
        labels: [String] = ["INBOX"],
        subject: String = "Hello",
        from: String = "carol@example.test",
        size: Int = 1_000,
        attachments: [Attachment] = []
    ) async throws -> String {
        let owner = account ?? accountA.id
        let message = Message(
            id: "m-\(id)", accountID: owner, threadID: id, internalDate: date(daysAgo: daysAgo), sizeEstimate: size, snippet: "snippet",
            subject: subject, from: EmailAddress(name: from.split(separator: "@").first.map { $0.capitalized + " Test" }, email: from),
            to: [EmailAddress(email: "alice@example.test")],
            labelIDs: labels, attachments: attachments
        )
        try await store.upsertThread(accountID: owner, threadID: id, messages: [message])
        return id
    }

    func search(_ text: String, mailbox: SearchMailbox = .allMail, accounts: AccountSelection? = nil) async throws -> SearchOutcome {
        try await service.search(text, scope: SearchScope(mailbox: mailbox, accounts: accounts ?? .account(accountA.id)))
    }
}

extension SearchOutcome {
    var threadIDs: [String] { results.map(\.thread.id) }
}
