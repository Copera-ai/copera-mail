import Foundation
import GNAppCore
import GNCore
import GNImap
import GNSmtp
import GNStore
import GNSync

// `gnative-probe sync <email> --seconds S`: runs a real AccountSync (IMAP over the pool, SMTP submitter) on a scratch database and
// prints counts and timings: the first paint, the backfill's progress and every event IDLE brings in. The scratch database is deleted.

private func syncSay(_ text: String) {
    FileHandle.standardOutput.write(Data((text + "\n").utf8))
}

private func syncFail(_ text: String, code: Int32 = 1) -> Never {
    FileHandle.standardError.write(Data(("gnative-probe sync: " + text + "\n").utf8))
    exit(code)
}

private func describe(_ kind: SyncEvent.Kind) -> String {
    switch kind {
    case let .threadsChanged(ids): "threadsChanged count=\(ids.count)"
    case .labelsChanged: "labelsChanged"
    case .countsChanged: "countsChanged"
    case let .newMessages(messages): "newMessages count=\(messages.count)"
    case let .progress(done, total): "progress \(done)/\(total)"
    case let .status(status): "status \(String(describing: status).split(separator: "(").first.map(String.init) ?? "")"
    case .actionFailed: "actionFailed"
    case .send: "send"
    case .snoozeWoke: "snoozeWoke"
    }
}

func runSyncProbe(arguments: [String]) async -> Never {
    let usage = "usage: gnative-probe sync <email> --seconds S [--no-backfill]"
    let flags = Array(arguments.dropFirst(3))
    guard arguments.count >= 3, arguments[1] == "--seconds", let limit = Int(arguments[2]), limit > 0, flags.allSatisfy({ $0 == "--no-backfill" }) else {
        syncFail(usage, code: 64)
    }
    let email = arguments[0]
    guard let allowlist = TestAccountAllowlist.load(), allowlist.allows(email) else {
        syncFail("the account is not in ~/.config/gnative/test-accounts.toml; refusing to run", code: 2)
    }
    guard let password = appPassword(for: email) else { syncFail("no App Password for this account") }

    let scratch = FileManager.default.temporaryDirectory.appending(path: "gnative-probe-\(UUID().uuidString)", directoryHint: .isDirectory)
    defer { try? FileManager.default.removeItem(at: scratch) }
    let store: MailStore
    do { store = try MailStore.open(at: scratch.appending(path: "mail.sqlite")) } catch { syncFail("could not open the scratch store") }
    let account = Account(email: email, name: "Probe")
    do { try await store.save(account: account) } catch { syncFail("could not save the account") }

    let services = AppServicesConfiguration.liveServices(account: account, password: password, config: SyncConfig())
    var config = services.config
    config.prefetch.isEnabled = { false }
    // A scratch database starts every run from zero, so the backfill would download the whole mailbox again: skip it when asked.
    config.backfillEnabled = !flags.contains("--no-backfill")
    let sync = AccountSync(accountID: account.id, server: services.server, submitter: services.submitter, store: store, config: config)
    let started = Date()
    @Sendable func elapsed() -> Double { Date().timeIntervalSince(started) }

    let reporter = Task {
        var firstPaint = false
        var lastProgress = -1.0
        var idleReady = false
        for await event in sync.events {
            switch event.kind {
            case .threadsChanged where !firstPaint:
                firstPaint = true
                let count = (try? await store.allMailUIDs(accountID: account.id).count) ?? 0
                syncSay(String(format: "first paint: %.2f s, messages=%d", elapsed(), count))
            case let .progress(done, total):
                if elapsed() - lastProgress >= 2 || done >= total {
                    lastProgress = elapsed()
                    syncSay(String(format: "backfill: %d/%d at %.1f s", done, total, elapsed()))
                }
            case let .status(status):
                syncSay(String(format: "status %@ at %.1f s", describe(.status(status)), elapsed()))
                if case .idle = status, !idleReady {
                    idleReady = true
                    // The first cycle is done and the IDLE connection is opening: the orchestrator can send the test mail now.
                    try? await Task.sleep(for: .seconds(3))
                    syncSay(String(format: "WAITING-FOR-IDLE-TEST-MAIL at %.1f s", elapsed()))
                }
            default:
                syncSay(String(format: "event %@ at %.1f s", describe(event.kind), elapsed()))
            }
        }
    }

    await sync.start()
    try? await Task.sleep(for: .seconds(limit))
    await sync.stop()
    reporter.cancel()
    let messages = (try? await store.allMailUIDs(accountID: account.id).count) ?? 0
    let labels = (try? await store.labels(accountID: account.id).count) ?? 0
    let inbox = (try? await store.threads(in: .label(account.id, SystemLabel.inbox), limit: 100_000).threads.count) ?? 0
    syncSay("done: messages in All Mail=\(messages) labels=\(labels) inbox threads=\(inbox) after \(limit) s")
    exit(0)
}
