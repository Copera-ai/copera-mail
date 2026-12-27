import Foundation
import GNCore

public struct SyncConfig: Sendable {
    /// Polling interval: the safety net under IDLE, which brings changes in seconds while the connection lives.
    public var pollInterval: TimeInterval = 60
    /// Newest Inbox messages whose headers the first sync stores before anything else (first paint).
    public var firstPaintCount = 100
    /// UIDs per UID FETCH of the All Mail backfill.
    public var backfillBatch = 500
    /// FETCH commands pipelined in one backfill step; between steps the connection is free for the user's own requests.
    public var backfillWindows = 4
    /// Whether the All Mail backfill runs after the first paint (tests turn it off to look at the first paint alone).
    public var backfillEnabled = true
    /// How often the local UIDs are compared with the server's to find expunged messages (and Trash and Spam are diffed).
    public var sweepInterval: TimeInterval = 300
    /// Keep an IDLE connection on the Inbox (off in tests that do not exercise it).
    public var idleEnabled = true
    /// Bytes of a new message read to find a login code (the whole message when it is smaller).
    public var codePrefixBytes = 16_384
    /// Wait between a user action and its upload: consecutive actions share a batch and Undo inside it never touches the network.
    public var flushDelay: TimeInterval = 0.75
    /// First wait after a transient upload failure; doubles up to `maxFlushBackoff`.
    public var flushBackoff: TimeInterval = 2
    public var maxFlushBackoff: TimeInterval = 60
    /// Attempts at an action before it is reverted.
    public var maxActionAttempts = 8
    public var sendBackoff: TimeInterval = 5
    public var maxSendAttempts = 5
    /// A scheduled send that goes out this long after its time is reported as late.
    public var lateSendThreshold: TimeInterval = 300
    public var draftsInterval: TimeInterval = 5 * 60
    /// How long finished journal entries (applied, reverted, cancelled) are kept for Undo.
    public var journalRetention: TimeInterval = 3_600
    public var journalPruneInterval: TimeInterval = 600
    /// A cycle that finds nothing republishes "synced" only when the last published time is older than this.
    public var quietStatusInterval: TimeInterval = 45
    /// A sync cycle that has done nothing (no event, no message stored) for this long is abandoned and reported as failed, so "Syncing…"
    /// can never stay on for good. A slow cycle that keeps working is never cut.
    public var cycleStallDeadline: TimeInterval = 120
    /// Opening a conversation (its bodies) gives up sooner: the reader shows what the store has instead of waiting.
    public var threadOpenDeadline: TimeInterval = 20
    /// A cycle that found nothing still refreshes the mailbox counts (STATUS) when the last refresh is older than this.
    public var countsInterval: TimeInterval = 30
    /// User labels are asked less often than the system mailboxes: one STATUS round trip each.
    public var labelCountsInterval: TimeInterval = 120
    /// The background download of bodies nobody opened yet.
    public var prefetch = PrefetchPolicy()

    public init() {}

    /// The polling interval, clamped to the 30 to 60 s the plan allows.
    public func withPollInterval(_ interval: TimeInterval) -> SyncConfig {
        var copy = self
        copy.pollInterval = min(max(interval, 30), 60)
        return copy
    }
}
