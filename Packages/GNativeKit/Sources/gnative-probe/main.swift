import Foundation

// gnative-probe: dev-only live checks against ONE allowlisted test account (~/.config/gnative/test-accounts.toml). Prints counts and
// timings only, never subjects, addresses, content or passwords. The App Password comes from ~/workspace/.secrets (or the Keychain).
//
//   gnative-probe imap <email> [--backfill N] [--idle SECONDS]   IMAP client checks (ImapProbe.swift)
//   gnative-probe smtp <email> [--verify] [--send-test <to>]      SMTP checks (SmtpProbe.swift)
//   gnative-probe labels <email> --create-delete-test               label create, rename, delete (LabelsProbe.swift)
//   gnative-probe sync <email> --seconds S [--no-backfill]        a real AccountSync on a scratch database (SyncProbe.swift)

let usage = """
usage: gnative-probe imap <email> [--backfill N] [--idle SECONDS]
       gnative-probe smtp <email> [--verify] [--send-test <to>]
       gnative-probe labels <email> --create-delete-test
       gnative-probe sync <email> --seconds S [--no-backfill]
The account must be listed in ~/.config/gnative/test-accounts.toml.
"""
let arguments = Array(CommandLine.arguments.dropFirst())
switch arguments.first {
case "imap": await runImapProbe(arguments: Array(arguments.dropFirst()))
case "smtp": await runSmtpProbe(arguments: Array(arguments.dropFirst()))
case "labels": await runLabelsProbe(arguments: Array(arguments.dropFirst()))
case "sync": await runSyncProbe(arguments: Array(arguments.dropFirst()))
default:
    FileHandle.standardError.write(Data((usage + "\n").utf8))
    exit(arguments.contains("--help") || arguments.contains("-h") ? 0 : 64)
}
