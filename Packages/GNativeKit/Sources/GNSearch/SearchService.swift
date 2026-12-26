import Foundation
import GNCore
import GNStore

/// What the search needs from an account's IMAP side: `UID SEARCH X-GM-RAW` on All Mail, answered as header records.
public protocol RemoteMessageSearching: Sendable {
    /// The messages matching the Gmail-syntax `query`, newest first, at most `limit`.
    func searchRemote(query: String, limit: Int) async throws -> [MessageHeaderRecord]
}

/// Runs a search: parses the Gmail syntax, answers from the local index at once, asks Gmail (`X-GM-RAW`) for every
/// account in scope, stores the server-only messages and merges everything.
public final class SearchService: Sendable {
    private let store: MailStore
    private let remotes: [AccountID: any RemoteMessageSearching]
    private let remoteLimit: Int
    private let now: @Sendable () -> Date

    /// - Parameters:
    ///   - remotes: the server search of each account. An account without one is searched locally only.
    ///   - remoteLimit: messages asked from the server per account.
    public init(
        store: MailStore,
        remotes: [AccountID: any RemoteMessageSearching],
        remoteLimit: Int = 25,
        now: @escaping @Sendable () -> Date = { Date() }
    ) {
        self.store = store
        self.remotes = remotes
        self.remoteLimit = remoteLimit
        self.now = now
    }

    /// - Parameter onLocal: called with the local answer before the server is asked, so the UI can show it right away.
    public func search(
        _ text: String,
        scope: SearchScope,
        limit: Int = 100,
        onLocal: (@Sendable (SearchOutcome) async -> Void)? = nil
    ) async throws -> SearchOutcome {
        let query = QueryParser.parse(text)
        guard !query.isEmpty else { return .empty }
        let accounts = try await accountIDs(scope.accounts)
        let remoteQuery = Self.remoteQuery(query, mailbox: scope.mailbox)
        let highlights = query.expression.highlightTerms

        // 1. Local, per account (each has its own address for from:me).
        var local = LocalAnswer()
        for account in accounts {
            let answer = try await localHits(query, account: account, mailbox: scope.mailbox, limit: limit)
            local.hits += answer.hits
            local.isExact = local.isExact && answer.isExact
        }
        let localKeys = Set(local.hits.map(Key.init))
        let localResults = try await results(for: local.hits, source: .local)
        if let onLocal {
            let context = OutcomeContext(query: query, remoteQuery: remoteQuery, highlights: highlights, isLocalExact: local.isExact, limit: limit)
            let partial = try await outcome(context, results: localResults, failures: [:])
            await onLocal(partial)
        }
        try Task.checkCancellation()

        // 2. Server, then hydrate what the cache does not have.
        let remote = await remoteHits(remoteQuery, accounts: accounts)
        try Task.checkCancellation()
        let fresh = remote.hits.filter { !localKeys.contains(Key($0)) }
        let hydrated = try await hydrate(fresh, records: remote.records)
        let remoteResults = try await results(for: hydrated, source: .remote)

        // 3. Merge: one per (account, thread), local first, newest first (stable).
        var seen = Set<Key>()
        let merged = (localResults + remoteResults).filter { seen.insert(Key(accountID: $0.thread.accountID, threadID: $0.thread.id)).inserted }
        let context = OutcomeContext(query: query, remoteQuery: remoteQuery, highlights: highlights, isLocalExact: local.isExact, limit: limit)
        return try await outcome(context, results: merged, failures: remote.failures)
    }

    // MARK: Pieces

    private struct Key: Hashable {
        var accountID: AccountID
        var threadID: String

        init(accountID: AccountID, threadID: String) {
            self.accountID = accountID
            self.threadID = threadID
        }

        init(_ hit: SearchHit) {
            self.init(accountID: hit.accountID, threadID: hit.threadID)
        }
    }

    private struct LocalAnswer {
        var hits: [SearchHit] = []
        var isExact = true
    }

    private struct RemoteAnswer {
        var hits: [SearchHit] = []
        var failures: [AccountID: String] = [:]
        var records: [AccountID: [MessageHeaderRecord]] = [:]
    }

    private func accountIDs(_ selection: AccountSelection) async throws -> [AccountID] {
        switch selection {
        case let .account(id): [id]
        case .all: try await store.accounts().map(\.id)
        case let .accounts(wanted): try await store.accounts().map(\.id).filter(wanted.contains)
        }
    }

    /// The server `q`: the canonical query plus the scope, unless the query names a folder itself.
    static func remoteQuery(_ query: Query, mailbox: SearchMailbox) -> String {
        let base = query.gmailString
        guard mailbox == .inbox, !query.expression.hasFolderTerm else { return base }
        return base.isEmpty ? "in:inbox" : base + " in:inbox"
    }

    private func localHits(_ query: Query, account: AccountID, mailbox: SearchMailbox, limit: Int) async throws -> LocalAnswer {
        let labels = try await store.labels(accountID: account)
        let me = try await store.account(id: account)?.email
        let context = TranslationContext(me: me, labels: labels, now: now(), calendar: .current)
        let translation = LocalTranslator.translate(query, context: context)
        var parts: [SearchExpression] = [translation.expression]
        if !query.expression.hasFolderTerm {
            switch mailbox {
            case .inbox: parts.append(.condition(.label(SystemLabel.inbox)))
            case .allMail: parts += [.not(.condition(.label(SystemLabel.trash))), .not(.condition(.label(SystemLabel.spam)))]
            }
        }
        let hits = try await store.search(SearchRequest(expression: .and(parts), accountIDs: [account], limit: limit))
        return LocalAnswer(hits: hits, isExact: translation.isExact)
    }

    /// Asks every account's server at once. A failure only marks that account (the local answer stands).
    private func remoteHits(_ remoteQuery: String, accounts: [AccountID]) async -> RemoteAnswer {
        let limit = remoteLimit
        let targets = accounts.compactMap { id in remotes[id].map { (id, $0) } }
        return await withTaskGroup(of: (AccountID, Result<[MessageHeaderRecord], any Error>).self) { group in
            for (id, remote) in targets {
                group.addTask {
                    do {
                        return (id, .success(try await remote.searchRemote(query: remoteQuery, limit: limit)))
                    } catch {
                        return (id, .failure(error))
                    }
                }
            }
            var answer = RemoteAnswer()
            var byAccount: [AccountID: [MessageHeaderRecord]] = [:]
            for await (id, result) in group {
                switch result {
                case let .success(records): byAccount[id] = records
                case let .failure(error):
                    if !(error is CancellationError) { answer.failures[id] = GNLog.errorKind(error) }
                }
            }
            for id in accounts {
                let records = byAccount[id] ?? []
                answer.records[id] = records
                var seen = Set<String>()
                for record in records where seen.insert(record.threadID).inserted {
                    answer.hits.append(SearchHit(accountID: id, threadID: record.threadID, date: record.internalDate))
                }
            }
            return answer
        }
    }

    /// Stores the messages the cache lacks (headers, snippet-less); returns the hits whose thread is in the store afterwards.
    private func hydrate(_ hits: [SearchHit], records: [AccountID: [MessageHeaderRecord]]) async throws -> [SearchHit] {
        for (account, list) in records {
            var fresh: [MessageHeaderRecord] = []
            for record in list where try await store.message(accountID: account, id: record.messageID) == nil { fresh.append(record) }
            if !fresh.isEmpty { try await store.upsertHeaders(accountID: account, records: fresh) }
        }
        var ready: [SearchHit] = []
        for hit in hits where try await store.thread(accountID: hit.accountID, id: hit.threadID) != nil { ready.append(hit) }
        return ready
    }

    private func results(for hits: [SearchHit], source: SearchResult.Source) async throws -> [SearchResult] {
        var out: [SearchResult] = []
        for hit in hits {
            if let thread = try await store.thread(accountID: hit.accountID, id: hit.threadID) {
                out.append(SearchResult(thread: thread, source: source))
            }
        }
        return out
    }

    private struct OutcomeContext {
        var query: Query
        var remoteQuery: String
        var highlights: [String]
        var isLocalExact: Bool
        var limit: Int
    }

    private func outcome(_ context: OutcomeContext, results: [SearchResult], failures: [AccountID: String]) async throws -> SearchOutcome {
        // Stable sort: equal dates keep local before remote.
        let ordered = results.enumerated().sorted { lhs, rhs in
            lhs.element.thread.lastDate != rhs.element.thread.lastDate
                ? lhs.element.thread.lastDate > rhs.element.thread.lastDate
                : lhs.offset < rhs.offset
        }.map(\.element)
        let cut = Array(ordered.prefix(context.limit))
        var names: [AccountID: [String: String]] = [:]
        for account in Set(cut.map(\.thread.accountID)) {
            let user = try await store.labels(accountID: account).filter { $0.kind == .user }
            names[account] = Dictionary(user.map { ($0.id, $0.name) }, uniquingKeysWith: { first, _ in first })
        }
        return SearchOutcome(
            remoteQuery: context.remoteQuery,
            results: cut,
            highlightTerms: context.highlights,
            suggestions: NarrowIt.suggestions(for: context.query, results: cut.map(\.thread), labelNames: names),
            isLocalExact: context.isLocalExact,
            remoteFailures: failures
        )
    }
}
