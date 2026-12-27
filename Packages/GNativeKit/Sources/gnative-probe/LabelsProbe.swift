import Foundation
import GNAppCore
import GNImap

// `gnative-probe labels <email> --create-delete-test`: creates a label named `gnative-probe-<timestamp>`, renames it, deletes it, and
// prints OK and timings only (never other label names). Only accounts of ~/.config/gnative/test-accounts.toml may run it.

private func labelsFail(_ text: String, code: Int32 = 1) -> Never {
    FileHandle.standardError.write(Data(("gnative-probe labels: " + text + "\n").utf8))
    exit(code)
}

private func describe(_ error: IMAPMailboxError) -> String {
    switch error {
    case .alreadyExists: "already exists"
    case .doesNotExist: "does not exist"
    case .reserved: "system label"
    case .invalidName: "invalid name"
    case let .imap(imap): "imap error: \(imap)"
    }
}

func runLabelsProbe(arguments: [String]) async -> Never {
    let usage = "usage: gnative-probe labels <email> --create-delete-test"
    guard arguments.count == 2, !arguments[0].hasPrefix("--"), arguments[1] == "--create-delete-test" else { labelsFail(usage, code: 64) }
    let email = arguments[0]
    // The allowlist is checked before the password file or the network are touched.
    guard let allowlist = TestAccountAllowlist.load(), allowlist.allows(email) else {
        labelsFail("the account is not in ~/.config/gnative/test-accounts.toml; refusing to run", code: 2)
    }
    guard let password = appPassword(for: email) else { labelsFail("no App Password available for the account") }

    let clock = ContinuousClock()
    let connection = IMAPConnection()
    let created = "gnative-probe-\(Int(Date().timeIntervalSince1970))"
    let renamed = created + "-renamed"
    var existing: [String] = []
    do {
        try await connection.connect()
        try await connection.establishSession(user: email, password: password)
        var started = clock.now
        try await connection.create(created)
        existing = [created]
        imapSay("create: OK, \(milliseconds(clock.now - started)) ms")
        started = clock.now
        try await connection.rename(created, to: renamed)
        existing = [renamed]
        imapSay("rename: OK, \(milliseconds(clock.now - started)) ms")
        let listed = try await connection.listMailboxes().contains { $0.name == renamed }
        imapSay("list shows the renamed label: \(listed)")
        started = clock.now
        try await connection.delete(renamed)
        existing = []
        imapSay("delete: OK, \(milliseconds(clock.now - started)) ms")
        let gone = try await connection.listMailboxes().contains { $0.name == renamed || $0.name == created } == false
        imapSay("label gone after delete: \(gone)")
        await connection.logout()
        exit(gone && listed ? 0 : 1)
    } catch let error as IMAPMailboxError {
        // Do not leave the probe's own label behind.
        for name in existing { try? await connection.delete(name) }
        await connection.close()
        labelsFail(describe(error))
    } catch {
        for name in existing { try? await connection.delete(name) }
        await connection.close()
        labelsFail("failed: \(error)")
    }
}
