import Foundation
import GNCore
@testable import GNImap
@testable import GNStore
@testable import GNSync
import Synchronization
import Testing

/// SW-106: foreground work goes first on the IMAP gate, backfill steps are small, and new mail arrives with its full body.
@Suite("Local-first open") struct LocalFirstTests {
    // MARK: Gate

    @Test func aForegroundWaiterIsServedBeforeQueuedBackgroundOnes() async throws {
        let gate = SerialGate()
        let order = Mutex<[String]>([])
        await gate.acquire(.background) // the running operation: never interrupted
        var tasks: [Task<Void, Never>] = []
        for name in ["bg1", "bg2", "fg1", "fg2"] {
            let priority: GatePriority = name.hasPrefix("fg") ? .foreground : .background
            let before = await gate.waitingCount
            tasks.append(Task {
                await GatePriority.$current.withValue(priority) {
                    _ = try? await gate.run { order.withLock { $0.append(name) } }
                }
            })
            // Wait until it is really queued, so the arrival order is the one written above.
            while await gate.waitingCount.foreground + gate.waitingCount.background == before.foreground + before.background {
                try await Task.sleep(for: .milliseconds(2))
            }
        }
        #expect(order.withLock { $0 }.isEmpty)
        await gate.release()
        for task in tasks { await task.value }
        #expect(order.withLock { $0 } == ["fg1", "fg2", "bg1", "bg2"])
    }

    @Test func theGateDefaultsToBackgroundPriority() {
        #expect(GatePriority.current == .background)
    }

    // MARK: Backfill

    @Test func everyBackfillHoldFetchesAtMostOneWindow() async throws {
        let env = try await Env {
            $0.firstPaintCount = 10
            $0.backfillBatch = 40
            $0.backfillWindows = 3
        }
        env.seed(150)
        await env.cycle()
        let finished = await env.log.wait { events in
            events.contains { if case let .progress(done, total) = $0.kind { done >= total && total > 0 } else { false } }
        }
        #expect(finished)
        let headerCalls = env.gmail.calls.filter { $0.hasPrefix("headers \(FakeGmail.allMail)") }
        #expect(headerCalls.count >= 4)
        for call in headerCalls {
            // "headers <mailbox> <set> <set>...": the mailbox name has a space of its own.
            let sets = call.dropFirst("headers \(FakeGmail.allMail) ".count).split(separator: " ")
            #expect(sets.count == 1, "\(call)")
        }
        #expect(try await env.store.allMailUIDs(accountID: env.id).count == 150)
    }

    // MARK: Thread open

    @Test func loadFullThreadFetchesTheNewestFirstAndSkipsTheBinSearch() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        let oldest = env.gmail.addMessage(thread: "d01", ageSeconds: 300, flags: ["\\Seen"])
        let middle = env.gmail.addMessage(thread: "d01", ageSeconds: 200, flags: ["\\Seen"])
        let newest = env.gmail.addMessage(thread: "d01", ageSeconds: 100)
        await env.cycle()
        for id in [oldest, middle, newest] { #expect(try await env.store.body(accountID: env.id, messageID: id, format: .full) == nil) }
        let before = env.gmail.calls.count
        try await env.sync.loadFullThread(id: "d01")
        let calls = Array(env.gmail.calls.dropFirst(before))
        #expect(calls.filter { $0.hasPrefix("bodies") } == ["bodies \(FakeGmail.allMail) 1", "bodies \(FakeGmail.allMail) 2"])
        #expect(!calls.contains { $0.hasPrefix("search-criteria") || $0.hasPrefix("identities") })
        for id in [oldest, middle, newest] { #expect(try await env.store.body(accountID: env.id, messageID: id, format: .full) != nil) }
        #expect(await env.log.changedThreads.contains("d01"))
    }

    @Test func aBinOnlyMessageIsFoundWithOneListingPerBin() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        env.seed(1)
        let binned = env.gmail.addMessage(thread: "e01", labels: ["\\Trash"], box: FakeGmail.trash)
        await env.cycle()
        let before = env.gmail.calls.count
        let raw = try await env.sync.rawMessage(messageID: binned)
        #expect(!raw.isEmpty)
        let calls = Array(env.gmail.calls.dropFirst(before))
        #expect(!calls.contains { $0.hasPrefix("search-criteria") })
        #expect(calls.filter { $0 == "identities \(FakeGmail.trash)" }.count == 1)
    }

    // MARK: Arrivals

    private func big(_ kilobytes: Int) -> String { String(repeating: "Lorem ipsum dolor sit amet. ", count: kilobytes * 1024 / 28) }

    @Test func newMailLargerThanThePrefixGetsItsFullBodyAfterArrival() async throws {
        let env = try await Env { $0.backfillEnabled = false }
        env.seed(2)
        await env.cycle()
        let fresh = env.gmail.addMessage(thread: "f01", subject: "Big", body: big(40))
        await env.cycle()
        let stored = try await env.store.body(accountID: env.id, messageID: fresh, format: .full)
        #expect((stored?.count ?? 0) > 16_384)
        #expect(await env.log.newMessages.map(\.messageID) == [fresh])
        #expect(await env.log.changedThreads.contains("f01"))
    }

    @Test func arrivalDownloadsRespectTheCountLimitAndTheSizeCap() async throws {
        let env = try await Env {
            $0.backfillEnabled = false
            $0.prefetch.newMailFullLimit = 2
            $0.prefetch.newMailFullMaxBytes = 60_000
        }
        env.seed(1)
        await env.cycle()
        let huge = env.gmail.addMessage(thread: "g01", body: big(80))
        let one = env.gmail.addMessage(thread: "g02", body: big(30))
        let two = env.gmail.addMessage(thread: "g03", body: big(30))
        let three = env.gmail.addMessage(thread: "g04", body: big(30))
        await env.cycle()
        func has(_ id: String) async throws -> Bool { try await env.store.body(accountID: env.id, messageID: id, format: .full) != nil }
        // The limit takes the first two arrivals (the huge one counts against it but is over the cap); the others wait for the click path.
        let bodies = [try await has(huge), try await has(one), try await has(two), try await has(three)]
        #expect(bodies[0] == false)
        #expect(bodies.filter { $0 }.count <= 2)
        #expect(bodies[3] == false)
    }
}
