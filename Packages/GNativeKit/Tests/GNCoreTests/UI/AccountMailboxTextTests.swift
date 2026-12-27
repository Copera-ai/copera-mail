import Foundation
@testable import GNCore
import Testing

@Suite("Account mailbox text") struct AccountMailboxTextTests {
    private let us = Locale(identifier: "en_US")
    private let now = Date(timeIntervalSince1970: 1_700_000_000)

    @Test func unknownBeforeTheFirstAnswer() {
        let text = AccountMailboxText(AccountMailboxSummary(), now: now, locale: us)
        #expect(text.messages == "—")
        #expect(text.inbox == "—")
        #expect(text.downloaded == "—")
        #expect(text.lastSynced == "—")
        #expect(text.storage == nil)
    }

    @Test func fullNumbersWithGrouping() {
        let summary = AccountMailboxSummary(allMailMessages: 44_904, inboxMessages: 12_480, inboxUnread: 1_284, downloadedMessages: 44_904)
        let text = AccountMailboxText(summary, now: now, locale: us)
        #expect(text.messages == "44,904 messages")
        #expect(text.inbox == "1,284 unread of 12,480")
        #expect(text.downloaded == "All headers downloaded")
    }

    @Test func groupingFollowsTheLocale() {
        let text = AccountMailboxText(AccountMailboxSummary(allMailMessages: 44_904), now: now, locale: Locale(identifier: "pt_BR"))
        #expect(text.messages == "44.904 messages")
    }

    @Test func downloadInFlightShowsProgress() {
        let summary = AccountMailboxSummary(allMailMessages: 44_904, download: .init(done: 4_200, total: 44_904))
        #expect(AccountMailboxText(summary, now: now, locale: us).downloaded == "Downloading… 4,200 of 44,904")
    }

    @Test func partialDownloadWithoutProgressShowsTheGap() {
        let summary = AccountMailboxSummary(allMailMessages: 44_904, downloadedMessages: 9_000)
        #expect(AccountMailboxText(summary, now: now, locale: us).downloaded == "9,000 of 44,904 headers")
    }

    @Test func lastSyncedIsRelative() {
        let recent = AccountMailboxText(AccountMailboxSummary(lastSync: now.addingTimeInterval(-20)), now: now, locale: us)
        #expect(recent.lastSynced == "Just now")
        let earlier = AccountMailboxText(AccountMailboxSummary(lastSync: now.addingTimeInterval(-120)), now: now, locale: us)
        #expect(earlier.lastSynced == "2 minutes ago")
    }

    @Test func singleMessageIsSingular() {
        #expect(AccountMailboxText(AccountMailboxSummary(allMailMessages: 1), now: now, locale: us).messages == "1 message")
    }
}
