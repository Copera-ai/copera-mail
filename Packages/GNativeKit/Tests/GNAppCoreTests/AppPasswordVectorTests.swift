import Foundation
import Testing

@testable import GNAppCore

/// Cross-platform vectors in `shared/vectors/app-password.json`, read by the Windows test suite too.
@Suite("AppPasswordInput vectors")
struct AppPasswordVectorTests {
    struct Case: Decodable, Sendable, CustomTestStringConvertible {
        let name: String
        let input: String
        let normalized: String
        let complete: Bool

        var testDescription: String { name }
    }

    /// Repository root: this file lives in Packages/GNativeKit/Tests/GNAppCoreTests.
    static let root = URL(fileURLWithPath: #filePath)
        .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        .deletingLastPathComponent().deletingLastPathComponent()

    static let cases: [Case] = {
        let url = root.appendingPathComponent("shared/vectors/app-password.json")
        guard let data = try? Data(contentsOf: url), let cases = try? JSONDecoder().decode([Case].self, from: data) else {
            return []
        }
        return cases
    }()

    @Test("The vector file loads")
    func loads() {
        #expect(Self.cases.count >= 10)
    }

    @Test("Normalizes like the shared vector", arguments: cases)
    func matchesVector(_ item: Case) {
        #expect(AppPasswordInput.normalized(item.input) == item.normalized)
        #expect(AppPasswordInput.isComplete(item.input) == item.complete)
    }
}
