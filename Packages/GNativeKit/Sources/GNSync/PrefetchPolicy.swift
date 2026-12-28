import Foundation

/// How the background prefetch of message bodies behaves. The closures are read on every round, so a Settings switch or a battery change
/// takes effect at once.
public struct PrefetchPolicy: Sendable {
    /// The "Download messages in the background" setting.
    public var isEnabled: @Sendable () -> Bool = { true }
    /// `false` on a low battery or in Low Power Mode (the app decides; the engine only asks).
    public var environmentAllows: @Sendable () -> Bool = { true }
    /// The prefetch stops once the blob cache holds this many bytes; `nil` means no limit.
    public var cacheLimitBytes: Int64?
    /// Threads downloaded at the same time.
    public var concurrency = 4
    /// Threads picked per round.
    public var batchSize = 8
    /// How long the prefetch stays quiet after the user last scrolled or paged.
    public var quietPeriod: TimeInterval = 4
    /// How often a paused prefetch looks again.
    public var pollInterval: TimeInterval = 1
    /// First wait after the server throttles; doubles up to `maxBackoff`.
    public var backoff: TimeInterval = 30
    public var maxBackoff: TimeInterval = 900
    /// Threads a fresh sync pulls in full, right away, before it announces them; a bigger catch-up leaves the bodies to the prefetch.
    public var newMailFullLimit = 25
    /// A new message bigger than this (by the server's size estimate) is not downloaded on arrival; opening it fetches it.
    public var newMailFullMaxBytes = 10_000_000

    public init() {}
}
