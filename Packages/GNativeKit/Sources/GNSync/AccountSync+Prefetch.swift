import Foundation
import GNCore
import GNStore
import os

extension AccountSync {
    // MARK: Signals

    /// The user scrolled or loaded a page: the prefetch stays quiet for `quietPeriod`.
    public func noteUserActivity() {
        lastUserActivity = clock.now()
    }

    /// Starts the prefetch if it is not running (after each cycle, and when the setting is switched on).
    func startPrefetch() {
        guard prefetchTask == nil, !Task.isCancelled, config.prefetch.isEnabled() else { return }
        prefetchTask = Task { [weak self] in
            await self?.runPrefetch()
            await self?.prefetchEnded()
        }
    }

    private func prefetchEnded() {
        prefetchTask = nil
    }

    /// Starts the prefetch without waiting for it; for tests.
    nonisolated func startPrefetchForTesting() {
        Task { await self.startPrefetch() }
    }

    /// Runs the prefetch to its end now; for tests. Normally `startPrefetch` does this in the background.
    func prefetchToCompletion() async {
        startPrefetch()
        _ = await prefetchTask?.value
    }

    // MARK: Worker

    /// Downloads, in the background, the full messages the store has without bodies: unread Inbox first, then the rest of the Inbox, then
    /// the other mailboxes. Ends when nothing is left, the setting is off, the machine is offline or low on power, or the cache is full.
    private func runPrefetch() async {
        let policy = config.prefetch
        var failures = 0
        while !Task.isCancelled {
            guard await prefetchPermitted() else { return }
            if isForegroundActive() {
                try? await clock.sleep(policy.pollInterval)
                continue
            }
            let candidates = (try? await store.threadsMissingBodies(accountID: accountID, limit: policy.batchSize + prefetchSkipped.count)) ?? []
            let ids = Array(candidates.filter { !prefetchSkipped.contains($0) }.prefix(policy.batchSize))
            guard !ids.isEmpty else {
                GNLog.prefetch.info("prefetch finished, nothing left")
                return
            }
            do {
                let started = clock.now()
                let stored = try await fetchInBackground(ids)
                prefetchSkipped.formUnion(Set(ids).subtracting(stored))
                failures = 0
                let seconds = clock.now().timeIntervalSince(started)
                GNLog.prefetch.info(
                    "batch asked=\(ids.count, privacy: .public) stored=\(stored.count, privacy: .public) seconds=\(seconds, privacy: .public)"
                )
                if !stored.isEmpty { emit(.threadsChanged(stored)) }
            } catch {
                if Task.isCancelled { return }
                GNLog.prefetch.error("batch failed: \(logText(error), privacy: .public)")
                switch SyncFailure(error) {
                case .rateLimited:
                    failures += 1
                    try? await clock.sleep(backoff(policy.backoff, policy.maxBackoff, failures))
                case .offline, .loginExpired:
                    return
                case .transient, .permanent:
                    prefetchSkipped.formUnion(ids)
                }
            }
        }
    }

    private func prefetchPermitted() async -> Bool {
        let policy = config.prefetch
        guard policy.isEnabled(), policy.environmentAllows() else { return false }
        switch status {
        case .offline, .loginExpired: return false
        default: break
        }
        if let limit = policy.cacheLimitBytes, ((try? await store.blobBytes()) ?? 0) >= limit { return false }
        return true
    }

    /// A cycle, a conversation opening or a page load is running, or the user just scrolled.
    private func isForegroundActive() -> Bool {
        if cycleRunning || foregroundBusy > 0 { return true }
        if let last = lastUserActivity, clock.now().timeIntervalSince(last) < config.prefetch.quietPeriod { return true }
        return false
    }

    /// Reads the bodies of the threads' messages that have none (`UID FETCH BODY.PEEK[]`, a few messages per command), writing each to the
    /// store as it lands. Returns the ids of the threads that now have all they could get.
    private func fetchInBackground(_ threadIDs: [String]) async throws -> [String] {
        var wanted: [String: String] = [:]
        for thread in threadIDs {
            for message in try await store.messages(accountID: accountID, threadID: thread)
            where try await store.body(accountID: accountID, messageID: message.id, format: .full) == nil {
                wanted[message.id] = thread
            }
        }
        let stored = Set(try await downloadBodies(messageIDs: Array(wanted.keys)))
        let incomplete = Set(wanted.filter { !stored.contains($0.key) }.map(\.value))
        return threadIDs.filter { !incomplete.contains($0) }
    }
}
