import Foundation
import Testing

@testable import GNMime

/// Cross-platform vectors in `shared/vectors/original-summary.json`, read by the Windows test suite too.
@Suite("OriginalSummary")
struct OriginalSummaryTests {
    struct Verdict: Decodable, Sendable {
        let verdict: String
        let ip: String?
        let domain: String?

        var value: AuthVerdict { AuthVerdict(verdict: verdict, ip: ip, domain: domain) }
    }

    struct Expect: Decodable, Sendable {
        let messageId: String?
        let date: Int64?
        let deliveredAfter: Int?
        let from: String?
        let to: String?
        let subject: String?
        let spf: Verdict?
        let dkim: Verdict?
        let dmarc: Verdict?
    }

    struct Case: Decodable, Sendable, CustomTestStringConvertible {
        let name: String
        let headers: String
        let expect: Expect

        var testDescription: String { name }
    }

    struct File: Decodable { let cases: [Case] }

    /// Repository root: this file lives in Packages/GNativeKit/Tests/GNMimeTests.
    static let root = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        .deletingLastPathComponent().deletingLastPathComponent()

    static let cases: [Case] = {
        let url = root.appendingPathComponent("shared/vectors/original-summary.json")
        guard let data = try? Data(contentsOf: url), let file = try? JSONDecoder().decode(File.self, from: data) else { return [] }
        return file.cases
    }()

    @Test("The vector file loads")
    func loads() {
        #expect(Self.cases.count >= 12)
    }

    @Test("Matches the shared vector", arguments: cases)
    func matchesVector(_ item: Case) {
        let summary = OriginalSummary.parse(raw: Data(item.headers.utf8))
        let expect = item.expect
        #expect(summary.messageID == expect.messageId)
        #expect(summary.date?.unix == expect.date)
        #expect(summary.deliveredAfterSeconds == expect.deliveredAfter)
        #expect(summary.from == expect.from)
        #expect(summary.to == expect.to)
        #expect(summary.subject == expect.subject)
        #expect(summary.spf == expect.spf?.value)
        #expect(summary.dkim == expect.dkim?.value)
        #expect(summary.dmarc == expect.dmarc?.value)
    }

    @Test("CRLF line endings and empty input")
    func crlfAndEmpty() {
        let crlf = "Subject: Hi\r\nAuthentication-Results: mx.google.com;\r\n dmarc=pass header.from=example.com\r\n\r\nbody"
        let summary = OriginalSummary.parse(raw: Data(crlf.utf8))
        #expect(summary.subject == "Hi")
        #expect(summary.dmarc?.verdict == "PASS")
        #expect(OriginalSummary.parse(raw: Data()) == OriginalSummary())
    }

    @Test("A header-like line in the body is not read")
    func bodyIsIgnored() {
        let raw = "Subject: Real\n\nSubject: Fake\nAuthentication-Results: mx.google.com; spf=pass\n"
        let summary = OriginalSummary.parse(raw: Data(raw.utf8))
        #expect(summary.subject == "Real")
        #expect(summary.spf == nil)
    }
}
