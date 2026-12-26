import Foundation
import GNAppCore
import GNSmtp

// `gnative-probe smtp <email> --verify` or `--send-test <to>`: live check of the GNSmtp client against a test account's Gmail
// SMTP (smtp.gmail.com:465). Prints status and timings only; never addresses, content or the password. The sender must be in
// ~/.config/gnative/test-accounts.toml; the recipient must be too, or listed in the GNATIVE_PROBE_EXTRA_RECIPIENTS environment
// variable (comma separated, for an address the owner approved as a test recipient).

private func smtpFail(_ text: String, code: Int32 = 1) -> Never {
    FileHandle.standardError.write(Data(("gnative-probe smtp: " + text + "\n").utf8))
    exit(code)
}

private enum SmtpAction {
    case verify
    case sendTest(to: String)
}

private func parseSmtpArguments(_ arguments: [String]) -> (email: String, action: SmtpAction) {
    let usage = "usage: gnative-probe smtp <email> (--verify | --send-test <to>)"
    guard let email = arguments.first, !email.hasPrefix("--"), arguments.count >= 2 else { smtpFail(usage, code: 64) }
    switch arguments[1] {
    case "--verify" where arguments.count == 2: return (email, .verify)
    case "--send-test" where arguments.count == 3: return (email, .sendTest(to: arguments[2]))
    default: smtpFail(usage, code: 64)
    }
}

private func isApprovedRecipient(_ address: String, allowlist: TestAccountAllowlist) -> Bool {
    if allowlist.allows(address) { return true }
    let extra = ProcessInfo.processInfo.environment["GNATIVE_PROBE_EXTRA_RECIPIENTS"] ?? ""
    return extra.split(separator: ",").contains { $0.trimmingCharacters(in: .whitespaces).lowercased() == address.lowercased() }
}

private func rfc2822Date() -> String {
    let formatter = DateFormatter()
    formatter.locale = Locale(identifier: "en_US_POSIX")
    formatter.timeZone = TimeZone(secondsFromGMT: 0)
    formatter.dateFormat = "EEE, dd MMM yyyy HH:mm:ss +0000"
    return formatter.string(from: Date())
}

private func describe(_ error: SMTPError) -> (text: String, code: Int32) {
    switch error {
    case .authenticationFailed: ("authenticationFailed (the server refused the credentials)", 3)
    case .timeout: ("timeout", 1)
    case let .connection(message): ("connection error: \(message)", 1)
    case let .rejectedRecipient(_, reply): ("recipient rejected: \(reply)", 1)
    case .messageTooLarge: ("message too large", 1)
    case let .transientFailure(code, text): ("temporary failure \(code): \(text)", 1)
    case let .permanentFailure(code, text): ("permanent failure \(code): \(text)", 1)
    case let .rejectedSender(text): ("sender rejected: \(text)", 1)
    case .authenticationUnsupported: ("no supported AUTH mechanism", 1)
    case .noRecipients: ("no recipients", 1)
    case let .protocolViolation(message): ("protocol violation: \(message)", 1)
    }
}

private func testMessage(from sender: String, to recipient: String) -> SMTPMessage {
    let identifier = UUID().uuidString.lowercased()
    let text = [
        "From: <\(sender)>",
        "To: <\(recipient)>",
        "Subject: gnative probe test",
        "Date: \(rfc2822Date())",
        "Message-ID: <\(identifier)@probe.invalid>",
        "MIME-Version: 1.0",
        "Content-Type: text/plain; charset=utf-8",
        "",
        "Fictitious message from the gnative probe. Nothing to do.",
        "",
    ].joined(separator: "\r\n")
    return SMTPMessage(sender: sender, recipients: [recipient], data: Data(text.utf8))
}

func runSmtpProbe(arguments: [String]) async -> Never {
    let (email, action) = parseSmtpArguments(arguments)
    // The allowlist is checked before the password file or the network are touched.
    guard let allowlist = TestAccountAllowlist.load(), allowlist.allows(email) else {
        smtpFail("the account is not in ~/.config/gnative/test-accounts.toml; refusing to run", code: 2)
    }
    if case let .sendTest(recipient) = action, !isApprovedRecipient(recipient, allowlist: allowlist) {
        smtpFail("the recipient is neither allowlisted nor in GNATIVE_PROBE_EXTRA_RECIPIENTS; refusing to send", code: 2)
    }
    guard let password = appPassword(for: email) else { smtpFail("no App Password available for the account") }
    let client = SMTPClient(configuration: .init(username: email, password: password))
    let clock = ContinuousClock()
    let started = clock.now
    do {
        switch action {
        case .verify:
            try await client.verify()
            imapSay("smtp verify: ok, \(milliseconds(clock.now - started)) ms")
        case let .sendTest(recipient):
            try await client.send(testMessage(from: email, to: recipient))
            imapSay("smtp send-test: accepted, \(milliseconds(clock.now - started)) ms")
        }
        exit(0)
    } catch {
        let (text, code) = describe(error)
        smtpFail(text, code: code)
    }
}
