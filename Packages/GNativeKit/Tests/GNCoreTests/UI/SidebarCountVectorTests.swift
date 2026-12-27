import Foundation
import Testing

@testable import GNCore

/// Cross-platform vectors in `shared/vectors/sidebar-count.json`, read by the Windows test suite too.
@Suite("Sidebar count vectors")
struct SidebarCountVectorTests {
    struct Case: Decodable, Sendable, CustomTestStringConvertible {
        let name: String
        let count: Int
        let locale: String
        let expect: String?

        var testDescription: String { name }
    }

    struct File: Decodable, Sendable {
        let cases: [Case]
    }

    /// Repository root: this file lives in Packages/GNativeKit/Tests/GNCoreTests/UI.
    static let root = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()

    static let cases: [Case] = {
        let url = root.appendingPathComponent("shared/vectors/sidebar-count.json")
        guard let data = try? Data(contentsOf: url), let file = try? JSONDecoder().decode(File.self, from: data) else { return [] }
        return file.cases
    }()

    @Test("The vector file loads")
    func loads() {
        #expect(Self.cases.count >= 10)
    }

    @Test("Formats like the shared vector", arguments: cases)
    func matchesVector(_ item: Case) {
        #expect(sidebarCount(item.count, locale: Locale(identifier: item.locale)) == item.expect)
    }
}
