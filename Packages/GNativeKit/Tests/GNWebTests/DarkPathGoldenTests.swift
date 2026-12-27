import Foundation
@testable import GNWeb
import Testing

/// SW-103: the dark path (DarkAdaptation + ContrastRepair) was optimised without changing its output. These fixtures are fictional
/// and deterministic; the expected values are the FNV-1a hashes (and lengths) of the output of the implementation before the
/// optimisation, so any byte of drift fails here.
@Suite("Dark path golden output")
struct DarkPathGoldenTests {
    private static let darkPage = RGBColor(red: 0x16 / 255, green: 0x18 / 255, blue: 0x1D / 255)
    private static let lightText = RGBColor(red: 0xE6 / 255, green: 0xE8 / 255, blue: 0xEE / 255)

    private static let white = RGBColor(red: 1, green: 1, blue: 1)
    private static let black = RGBColor(red: 0, green: 0, blue: 0)

    static func fnv(_ text: String) -> UInt64 {
        var hash: UInt64 = 0xcbf29ce484222325
        for byte in text.utf8 { hash = (hash ^ UInt64(byte)) &* 0x100000001b3 }
        return hash
    }

    /// A CI report like the reader bench: a long table with inline colours, links and many remote images.
    static func report(rows: Int, images: Int) -> String {
        var html = "<div style=\"font-family:Arial,sans-serif;color:#24292f\"><h2 style=\"margin:0 0 8px\">Build report</h2>"
        for badge in 0..<images { html += "<img src=\"https://ci.example.test/badge/\(badge).png\" width=\"120\" height=\"20\" alt=\"badge\"> " }
        html += "<table width=\"100%\" cellpadding=\"6\" style=\"border-collapse:collapse;margin-top:12px\">"
        for row in 0..<rows {
            let color = row % 7 == 0 ? "#cf222e" : "#1a7f37"
            html += "<tr style=\"background:\(row % 2 == 0 ? "#f6f8fa" : "#ffffff")\">"
            html += "<td style=\"border:1px solid #d0d7de;font-size:13px\">suite/case-\(row)</td>"
            html += "<td style=\"border:1px solid #d0d7de;color:\(color);font-weight:600\">\(row % 7 == 0 ? "FAILED" : "passed")</td>"
            html += "<td style=\"border:1px solid #d0d7de\">\(row % 90).\(row % 10)s</td>"
            html += "<td style=\"border:1px solid #d0d7de\"><a href=\"https://ci.example.test/run/\(row)\">details</a></td></tr>"
        }
        return html + "</table></div>"
    }

    /// Mixed colour syntaxes, style sheets, legacy attributes, hidden text, entities and non-ASCII text.
    static let mixed = """
    <style>.card { background: #f6f8fa; border: 1px solid #d0d7de; color: #24292f } a.link { color: #0969da } \
    .x{background-color:rgba(255,255,255,0.5);color:hsl(210,10%,20%)}</style>
    <table width="100%" bgcolor="#ffffff" border="1" bordercolor="#cccccc"><tr><td style="background-color:#ffffff;color:#333;font-family:sans-serif">
    <font color="#444444" face="Arial">Olá, mundo — café ☕ 日本語</font>
    <p style="color:rgba(0,0,0,0.87);background:white">Translucent text</p>
    <p style="color:#fff;background:#fafafa">Low contrast on light</p>
    <p style="color:#888;background-color:#eee;display:none">Hidden</p>
    <p style="color:hsl(0,0%,10%);border-bottom:2px solid lightgray">HSL text</p>
    <p style="font-size:30px;color:#bbb;background:#fff">Large</p>
    <a class="link" href="https://example.com/a?x=1&amp;y=2" style="background-color:#10a37f;color:#ffffff;padding:8px">Button &amp; more</a>
    <a style="color:#0a3d91" href="https://example.com/b">Dark link</a><a style="color:#ffcc00" href="https://example.com/c">Yellow</a>
    <div style="background:url(https://example.com/bg.png);color:#111">Image bg</div><div style="background:linear-gradient(#fff,#eee);color:#222">Gradient</div>
    <div style="color:var(--x);background:#fff">var()</div><span style="color:navy;background:ghostwhite">Named</span>
    <center bgcolor="#f0f0f0"><b style="color:#999">bold</b><br/><img src="data:image/gif;base64,R0lGODlhAQABAAAAACw=" width="1" height="1"></center>
    </td></tr></table>
    """

    static let alreadyDark = "<div style=\"background:#101010;color:#eee\"><p style=\"color:#333\">Dark mail</p></div>"
    static let shipsDark = "<style>@media (prefers-color-scheme: dark){ body{background:#000} }</style><p style=\"color:#fff;background:#fff\">x</p>"

    static let fixtures: [(name: String, html: String)] = [
        ("report-small", report(rows: 40, images: 8)),
        ("report-mid", report(rows: 300, images: 40)),
        ("report-large", report(rows: 1100, images: 160)),
        ("mixed", mixed),
        ("already-dark", alreadyDark),
        ("ships-dark", shipsDark),
    ]

    static func darkOutputs() -> [String: String] {
        var result: [String: String] = [:]
        for (name, html) in fixtures {
            let adapted = DarkAdaptation.adapt(html, pageBackground: darkPage)
            result[name + "/adapt"] = adapted
            result[name + "/repair"] = ContrastRepair.repair(adapted, pageBackground: darkPage, pageText: lightText).html
            for dark in [true, false] {
                let appearance = MessageAppearance(
                    isDark: dark, backgroundHex: dark ? "#16181D" : "#FFFFFF", textHex: dark ? "#E6E8EE" : "#1D1D1F", secondaryTextHex: "#A3AAB8",
                    linkHex: "#5AA2FF", ruleHex: "#3A3F4B", codeBackgroundHex: "#1A1D24"
                )
                result[name + (dark ? "/doc-dark" : "/doc-light")] = MessageDocument.build(
                    html: html, plainText: "", generation: 1, index: 0, appearance: appearance, preventTracking: true
                ).html
            }
            result[name + "/light"] = ContrastRepair.repair(html, pageBackground: Self.white, pageText: Self.black).html
        }
        return result
    }

    @Test("Output hashes match the pre-optimisation implementation")
    func golden() {
        let outputs = Self.darkOutputs()
        var lines: [String] = []
        for key in outputs.keys.sorted() { lines.append("\"\(key)\": (\(outputs[key]!.utf8.count), 0x\(String(Self.fnv(outputs[key]!), radix: 16)))") }
        for key in outputs.keys.sorted() {
            guard let expected = Self.expected[key] else { Issue.record("missing golden for \(key)\n\(lines.joined(separator: ",\n"))"); continue }
            #expect(outputs[key]!.utf8.count == expected.0, "length of \(key)")
            #expect(Self.fnv(outputs[key]!) == expected.1, "hash of \(key)")
        }
    }

    /// Prints the time of each stage on the large report (informational; run in release for meaningful numbers).
    @Test("Timing of the dark path on the large report")
    func timing() {
        let html = Self.report(rows: 1100, images: 160)
        func time(_ label: String, _ body: () -> Void) {
            let start = ContinuousClock.now
            body()
            print("SW103-TIMING \(label): \(Double((ContinuousClock.now - start) / .microseconds(1)) / 1000) ms")
        }
        var adapted = html
        time("adapt") { adapted = DarkAdaptation.adapt(html, pageBackground: Self.darkPage) }
        time("repair-dark") { _ = ContrastRepair.repair(adapted, pageBackground: Self.darkPage, pageText: Self.lightText) }
        time("repair-light") { _ = ContrastRepair.repair(html, pageBackground: Self.white, pageText: Self.black) }
        for dark in [false, true] {
            let appearance = MessageAppearance(
                isDark: dark, backgroundHex: dark ? "#16181D" : "#FFFFFF", textHex: dark ? "#E6E8EE" : "#1D1D1F", secondaryTextHex: "#A3AAB8",
                linkHex: "#5AA2FF", ruleHex: "#3A3F4B", codeBackgroundHex: "#1A1D24"
            )
            time(dark ? "build-dark" : "build-light") {
                _ = MessageDocument.build(html: html, plainText: "", generation: 1, index: 0, appearance: appearance, preventTracking: true)
            }
        }
    }

    static let expected: [String: (Int, UInt64)] = [
        "already-dark/adapt": (84, 0x48fbf64b7743ceeb),
        "already-dark/doc-dark": (1320, 0xc64dc295c60de3d9),
        "already-dark/doc-light": (1322, 0x9d44785b48a8ed91),
        "already-dark/light": (98, 0x1a28abd158517e5),
        "already-dark/repair": (98, 0x1a28abd158517e5),
        "mixed/adapt": (1478, 0x153336158f8b12f8),
        "mixed/doc-dark": (2711, 0xcc6ff56a79474f57),
        "mixed/doc-light": (2748, 0x3ebd117d1a436727),
        "mixed/light": (1524, 0x7550cef5de709f9b),
        "mixed/repair": (1489, 0x10241128b7272051),
        "report-large/adapt": (373399, 0x8f50d7a34cb5a0a0),
        "report-large/doc-dark": (374621, 0xf7d289576962152e),
        "report-large/doc-light": (374623, 0x1a771d64f1d88cbe),
        "report-large/light": (373399, 0x4af13bec5240ecf4),
        "report-large/repair": (373399, 0x8f50d7a34cb5a0a0),
        "report-mid/adapt": (101429, 0x8e52bfe07cf5cd),
        "report-mid/doc-dark": (102651, 0xee21435df8dd27f7),
        "report-mid/doc-light": (102653, 0xc13911183b6e1d24),
        "report-mid/light": (101429, 0x44cd4a34bbc0fab2),
        "report-mid/repair": (101429, 0x8e52bfe07cf5cd),
        "report-small/adapt": (13841, 0x6a16ee41594b5bf6),
        "report-small/doc-dark": (15063, 0x20fe0334fade6128),
        "report-small/doc-light": (15065, 0x98a29612ea406fee),
        "report-small/light": (13841, 0xbc15787b78812e94),
        "report-small/repair": (13841, 0x6a16ee41594b5bf6),
        "ships-dark/adapt": (118, 0x533865397c37d9fc),
        "ships-dark/doc-dark": (1354, 0xa81d46c34aa27052),
        "ships-dark/doc-light": (1356, 0x25180b49f0d446ba),
        "ships-dark/light": (132, 0xa4a436d93470538a),
        "ships-dark/repair": (132, 0xa4a436d93470538a),
    ]
}
