import Foundation
@testable import GNCore
import Testing

@Suite("Settings logic")
struct SettingsLogicTests {
    @Test func hexIsNormalizedOrRejected() {
        #expect(HexColor.normalize("#3fa7d6") == "#3FA7D6")
        #expect(HexColor.normalize("3FA7D6") == "#3FA7D6")
        #expect(HexColor.normalize(" #3fa ") == "#33FFAA")
        for bad in ["", "#", "#12", "#12345", "#1234567", "zzzzzz", "#12 456", "#ÅÅÅÅÅÅ"] {
            #expect(HexColor.normalize(bad) == nil, Comment(rawValue: bad))
        }
        #expect(HexColor.isValid("#000000") && !HexColor.isValid("#00000g"))
    }

    @Test func hueRoundTripsThroughTheStrip() throws {
        #expect(HexColor.fromHue(0) == HexColor.fromHue(360))
        for degrees in stride(from: 0.0, to: 360.0, by: 20) {
            let hex = HexColor.fromHue(degrees)
            #expect(HexColor.isValid(hex))
            let back = try #require(HexColor.hue(of: hex))
            let gap = min(abs(back - degrees), 360 - abs(back - degrees))
            #expect(gap < 1.5, Comment(rawValue: "\(degrees) -> \(hex) -> \(back)"))
        }
        #expect(HexColor.hue(of: "#808080") == 0)
        #expect(HexColor.hue(of: "nope") == nil)
    }

    @Test func byteTextAndShares() {
        #expect(ByteText.short(900_000_000) == "900 MB")
        #expect(ByteText.short(1_800_000_000) == "1.8 GB")
        #expect(ByteText.short(2_000) == "2 KB")
        #expect(ByteText.short(12) == "12 B")
        #expect(ByteText.short(-5) == "0 B")
        let shares = ByteText.shares([900, 700, 200])
        #expect(shares.reduce(0, +) > 0.999 && shares[0] == 0.5)
        #expect(ByteText.shares([0, 0]) == [0, 0])
    }

    @MainActor
    @Test func newPreferenceFieldsRoundTripAndDefault() throws {
        let suite = "gn.test.settings-\(UUID().uuidString)"
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = PreferencesStore(defaults: defaults)
        #expect(!store.app.appearance.keepSidebarDark && store.app.reading.showTrackerCount && store.app.reading.showSenderLogos)
        #expect(!store.app.general.hideDockIcon && !store.app.general.clearClipboardAfterCode)
        store.app.appearance.keepSidebarDark = true
        store.app.reading.showSenderLogos = false
        store.app.general.hideDockIcon = true
        let again = PreferencesStore(defaults: defaults)
        #expect(again.app.appearance.keepSidebarDark && !again.app.reading.showSenderLogos && again.app.general.hideDockIcon)
        // A panel stored before these fields existed still loads with their defaults.
        defaults.set(Data(#"{"theme":"dark"}"#.utf8), forKey: PreferencesStorage.prefix + "panel.appearance")
        let old = PreferencesStore(defaults: defaults).app.appearance
        #expect(old.theme == .dark && !old.keepSidebarDark)
    }
}
