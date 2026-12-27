import Foundation
import GNAppCore
import GNImap
import Security

// `gnative-probe imap <email> [--backfill N] [--idle SECONDS] [--wrong-password]`: live check of the GNImap client against a
// test account's Gmail IMAP. Prints counts, timings and capability names only; never content, addresses or the password.

let imapKeychainService = "dev.christiancuri.gnative.test-imap"

func imapSay(_ text: String) {
    FileHandle.standardOutput.write(Data((text + "\n").utf8))
}

func imapFail(_ text: String, code: Int32 = 1) -> Never {
    FileHandle.standardError.write(Data(("gnative-probe imap: " + text + "\n").utf8))
    exit(code)
}

/// The JSON file `{"accounts": {"<email>": "<password>"}}` is read first (no Keychain prompts); the Keychain item is the fallback.
func passwordFromFile(for email: String) -> String? {
    let url = FileManager.default.homeDirectoryForCurrentUser.appending(path: "workspace/.secrets/gnative-test-app-passwords.json")
    guard let data = try? Data(contentsOf: url),
          let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
          let accounts = root["accounts"] as? [String: String],
          let value = accounts[email] ?? accounts.first(where: { $0.key.lowercased() == email.lowercased() })?.value
    else { return nil }
    return value.trimmingCharacters(in: .whitespacesAndNewlines)
}

func appPassword(for email: String) -> String? {
    if let fromFile = passwordFromFile(for: email), !fromFile.isEmpty { return fromFile }
    let query: [String: Any] = [
        kSecClass as String: kSecClassGenericPassword,
        kSecAttrService as String: imapKeychainService,
        kSecAttrAccount as String: email,
        kSecReturnData as String: true,
        kSecMatchLimit as String: kSecMatchLimitOne,
    ]
    var item: CFTypeRef?
    guard SecItemCopyMatching(query as CFDictionary, &item) == errSecSuccess, let data = item as? Data else { return nil }
    return String(data: data, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines)
}

func milliseconds(_ duration: Duration) -> Int {
    let parts = duration.components
    return Int(parts.seconds * 1000 + parts.attoseconds / 1_000_000_000_000_000)
}

func seconds(_ duration: Duration) -> Double {
    Double(milliseconds(duration)) / 1000
}

private struct ImapOptions {
    var email = ""
    var backfill: Int?
    var idleSeconds: Int?
    var wrongPassword = false
    var bodyStructure = false
    var batchSize = 500
    var window = 8
}

private func parseImapOptions(_ arguments: [String]) -> ImapOptions {
    let usage = "usage: gnative-probe imap <email> [--backfill N] [--batch N] [--window N] [--idle SECONDS] [--bodystructure] [--wrong-password]"
    guard let email = arguments.first, !email.hasPrefix("--") else { imapFail(usage, code: 64) }
    var options = ImapOptions(email: email)
    func number(at index: Int) -> Int {
        guard index < arguments.count, let value = Int(arguments[index]), value > 0 else { imapFail(usage, code: 64) }
        return value
    }
    var index = 1
    while index < arguments.count {
        switch arguments[index] {
        case "--backfill": options.backfill = number(at: index + 1); index += 2
        case "--idle": options.idleSeconds = number(at: index + 1); index += 2
        case "--batch": options.batchSize = number(at: index + 1); index += 2
        case "--window": options.window = number(at: index + 1); index += 2
        case "--wrong-password": options.wrongPassword = true; index += 1
        case "--bodystructure": options.bodyStructure = true; index += 1
        default: imapFail(usage, code: 64)
        }
    }
    return options
}

func runImapProbe(arguments: [String]) async -> Never {
    let options = parseImapOptions(arguments)
    let email = options.email
    let backfill = options.backfill
    let idleSeconds = options.idleSeconds
    let wrongPassword = options.wrongPassword
    // The allowlist is checked before the Keychain or the network are touched.
    guard let allowlist = TestAccountAllowlist.load(), allowlist.allows(email) else {
        imapFail("the account is not in ~/.config/gnative/test-accounts.toml; refusing to run", code: 2)
    }
    let password: String
    if wrongPassword {
        password = "wrong-password-for-the-probe"
    } else {
        guard let stored = appPassword(for: email) else { imapFail("no App Password in the Keychain (service \(imapKeychainService))") }
        password = stored
    }

    let clock = ContinuousClock()
    let connection = IMAPConnection()
    do {
        let started = clock.now
        try await connection.connect()
        imapSay("connected + greeting: \(milliseconds(clock.now - started)) ms")
        let capabilities = try await connection.capability()
        imapSay("capabilities (\(capabilities.count)): \(capabilities.joined(separator: " "))")
        let loginStarted = clock.now
        try await connection.establishSession(user: email, password: password)
        let negotiated = await connection.capabilities
        imapSay(
            "login + capability + enable + compress: ok, \(milliseconds(clock.now - loginStarted)) ms; "
                + "compressed=\(await connection.isCompressed) condstore=\(negotiated.contains("CONDSTORE"))"
        )
        if let backfill { try await runBackfill(connection, count: backfill, options: options, clock: clock) }
        if let idleSeconds { try await runIdle(connection, seconds: idleSeconds, clock: clock) }
        await connection.logout()
        imapSay("logout: ok")
        exit(0)
    } catch {
        await connection.close()
        switch (error as? IMAPError) ?? .connection("\(error)") {
        case .authenticationFailed: imapFail("authenticationFailed (the server refused the credentials)", code: 3)
        case .timeout: imapFail("timeout")
        case let .connection(message): imapFail("connection error: \(message)")
        case let .protocolViolation(message): imapFail("protocol violation: \(message)")
        case let .commandFailed(code, _): imapFail("command failed (code: \(String(describing: code)))")
        }
    }
}

private func runBackfill(_ connection: IMAPConnection, count: Int, options: ImapOptions, clock: ContinuousClock) async throws {
    let batchSize = options.batchSize
    let window = options.window
    let bodyStructure = options.bodyStructure
    let listStarted = clock.now
    let mailboxes = try await connection.listMailboxes()
    let allMail = mailboxes.first { $0.has("\\All") }?.name ?? "[Gmail]/All Mail"
    let hasAllAttribute = mailboxes.contains { $0.has("\\All") }
    imapSay("list: \(milliseconds(clock.now - listStarted)) ms; mailboxes: \(mailboxes.count); \\All attribute found: \(hasAllAttribute)")
    let started = clock.now
    let status = try await connection.select(allMail, readOnly: true)
    imapSay("examine: \(milliseconds(clock.now - started)) ms")
    imapSay("examine All Mail: exists=\(status.exists) uidValidity=\(status.uidValidity != nil) highestModSeq=\(status.highestModSeq != nil)")
    let items = "UID FLAGS X-GM-MSGID X-GM-THRID X-GM-LABELS INTERNALDATE RFC822.SIZE "
        + "BODY.PEEK[HEADER.FIELDS (FROM TO CC SUBJECT DATE MESSAGE-ID IN-REPLY-TO REFERENCES)]" + (bodyStructure ? " BODYSTRUCTURE" : "")
    var withAttachments = 0
    var withStructure = 0
    var decoded = 0
    var incomplete = 0
    var bytes = 0
    var records = 0
    var firstRecord: Duration?
    let available = min(count, status.exists)
    // Newest first, in ranges of `batchSize` message sequence numbers (the newest messages have the highest numbers), all
    // pipelined: up to `window` FETCH commands are in flight at once and share the server's latency.
    var sets: [String] = []
    var end = status.exists
    let floor = status.exists - available
    while end > floor {
        let begin = max(floor, end - batchSize) + 1
        sets.append("\(begin):\(end)")
        end = begin - 1
    }
    for try await record in await connection.fetchStream(sequenceSets: sets, items: items, window: window) {
        records += 1
        if let flag = record.hasAttachments {
            withStructure += 1
            if flag { withAttachments += 1 }
        }
        if firstRecord == nil { firstRecord = clock.now - started }
        if record.uid != nil, record.flags != nil, record.gmMsgID != nil, record.gmThreadID != nil, record.labels != nil,
           record.internalDate != nil, record.size != nil, let header = record.headerFields {
            decoded += 1
            bytes += header.count
        } else {
            incomplete += 1
        }
    }
    let batches = sets.count
    imapSay("pipelined: window=\(window) records=\(records) first record after \(firstRecord.map { milliseconds($0) } ?? 0) ms")
    imapSay(
        "backfill: requested=\(count) available=\(available) decoded=\(decoded) incomplete=\(incomplete) "
            + "batches=\(batches) header bytes=\(bytes)"
    )
    imapSay(String(format: "backfill time (select+fetch): %.2f s", seconds(clock.now - started)))
    if bodyStructure { imapSay("bodystructure: parsed=\(withStructure) with attachments=\(withAttachments)") }
}

private func runIdle(_ connection: IMAPConnection, seconds limit: Int, clock: ContinuousClock) async throws(IMAPError) {
    _ = try await connection.select("INBOX", readOnly: true)
    let started = clock.now
    let stream = try await connection.idle()
    imapSay("idle: listening on INBOX for \(limit) s")
    let stopper = Task {
        try? await Task.sleep(for: .seconds(limit))
        await connection.stopIdle()
    }
    var seen: [String: Int] = [:]
    for await event in stream {
        imapSay(String(format: "idle event: %@ at +%.1f s", event.kindName, seconds(clock.now - started)))
        seen[event.kindName, default: 0] += 1
    }
    stopper.cancel()
    imapSay("idle finished: events=\(seen.values.reduce(0, +)) \(seen.sorted { $0.key < $1.key }.map { "\($0.key)=\($0.value)" }.joined(separator: " "))")
}
