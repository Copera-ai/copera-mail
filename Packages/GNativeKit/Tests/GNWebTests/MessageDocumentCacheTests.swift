import Foundation
@testable import GNWeb
import Testing

@MainActor
@Suite("Message document cache and web view pool")
struct MessageDocumentCacheTests {
    private let appearance = MessageAppearance(
        isDark: false, textHex: "#111111", secondaryTextHex: "#666666", linkHex: "#0a64d6", ruleHex: "#dddddd", codeBackgroundHex: "#f2f2f4"
    )

    private func key(_ id: String, quote: Bool = false, dark: Bool = false) -> MessageDocumentCache.Key {
        var look = appearance
        look.isDark = dark
        return MessageDocumentCache.Key(
            messageID: id, index: 0, htmlLength: 10, textLength: 0, quote: quote, preventTracking: true, inlineContentIDs: [], appearance: look
        )
    }

    private func document(_ text: String) -> MessageDocument { MessageDocument(html: text, report: RemoteContentReport()) }

    @Test func buildsOnceAndServesTheSecondRequestFromMemory() async {
        let cache = MessageDocumentCache()
        let first = await cache.document(for: key("a")) { MessageDocument(html: "built", report: RemoteContentReport()) }
        #expect(first.html == "built")
        #expect(cache.cached(key("a"))?.html == "built")
        // The second build closure must not run.
        let second = await cache.document(for: key("a")) { MessageDocument(html: "again", report: RemoteContentReport()) }
        #expect(second.html == "built")
    }

    @Test func aDifferentThemeOrQuoteIsADifferentDocument() async {
        let cache = MessageDocumentCache()
        _ = await cache.document(for: key("a")) { MessageDocument(html: "light", report: RemoteContentReport()) }
        #expect(cache.cached(key("a", dark: true)) == nil)
        #expect(cache.cached(key("a", quote: true)) == nil)
    }

    @Test func dropsTheLeastRecentlyUsedPastTheEntryLimit() async {
        let cache = MessageDocumentCache(maxEntries: 2)
        _ = await cache.document(for: key("a")) { MessageDocument(html: "a", report: RemoteContentReport()) }
        _ = await cache.document(for: key("b")) { MessageDocument(html: "b", report: RemoteContentReport()) }
        _ = cache.cached(key("a"))
        _ = await cache.document(for: key("c")) { MessageDocument(html: "c", report: RemoteContentReport()) }
        #expect(cache.cached(key("b")) == nil)
        #expect(cache.cached(key("a")) != nil)
        #expect(cache.cached(key("c")) != nil)
    }

    @Test func staysUnderTheByteBudget() async {
        let cache = MessageDocumentCache(maxEntries: 10, maxBytes: 100)
        for id in ["a", "b", "c"] {
            _ = await cache.document(for: key(id)) { MessageDocument(html: String(repeating: "x", count: 60), report: RemoteContentReport()) }
        }
        #expect(cache.totalBytes <= 100)
        #expect(cache.count == 1)
        #expect(cache.cached(key("c")) != nil)
    }

    @Test func buildsTheSameDocumentAsTheDirectCall() async {
        let cache = MessageDocumentCache()
        let html = "<p>Hello</p><img src=\"https://cdn.example/a.png\">"
        let direct = MessageDocument.build(html: html, plainText: "", generation: 1, index: 0, appearance: appearance)
        let cached = await cache.document(for: key("h")) {
            MessageDocument.build(html: html, plainText: "", generation: 1, index: 0, appearance: MessageAppearance(
                isDark: false, textHex: "#111111", secondaryTextHex: "#666666", linkHex: "#0a64d6", ruleHex: "#dddddd", codeBackgroundHex: "#f2f2f4"
            ))
        }
        #expect(cached == direct)
    }

    @Test func theWebViewPoolReusesAndCapsItsViews() {
        let pool = MessageWebControllerPool(capacity: 2)
        let first = pool.take()
        let second = pool.take()
        let third = pool.take()
        pool.give(first)
        pool.give(first)
        #expect(pool.spareCount == 1)
        pool.give(second)
        pool.give(third)
        #expect(pool.spareCount == 2)
        let reused = pool.take()
        #expect(reused === second || reused === first)
        #expect(pool.spareCount == 1)
        pool.warm(2)
        #expect(pool.spareCount == 2)
    }
}
