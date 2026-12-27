import Foundation
import os
import Synchronization

/// The stages of showing a conversation in the reader. Each one is an `os_signpost` interval (subsystem `ai.copera.mail`,
/// category `reader`, visible in Instruments > os_signpost) and, when a recorder is on, a timed record for the benchmark.
public enum ReaderStage: String, Sendable, CaseIterable {
    /// Selection changed until the conversation is on screen (header and rows).
    case select
    /// The provider reads thread, messages and bodies from the store and parses them.
    case load
    /// Sanitising and styling one message into the HTML document (or reading it from the cache).
    case prepare
    /// The web view navigates until the document is committed and finished.
    case webLoad
    /// Selection until the first message body reported its height (the body is painted).
    case bodyVisible
}

/// Signposts and optional timing records for the reader. No mailbox content goes in: only stage names and short tags.
public enum ReaderTrace {
    /// One measured interval.
    public struct Record: Sendable, Equatable {
        public var stage: ReaderStage
        public var milliseconds: Double
        public var tag: String
    }

    /// A running interval; give it back to `end`.
    public struct Interval: Sendable {
        fileprivate let stage: ReaderStage
        fileprivate let tag: String
        fileprivate let state: OSSignpostIntervalState
        fileprivate let start: ContinuousClock.Instant
    }

    private static let signposter = OSSignposter(subsystem: GNLog.subsystem, category: "reader")
    private static let recorded = Mutex<[Record]?>(nil)

    /// Starts keeping records (a benchmark or a test). Stops and returns them with `stopRecording`.
    public static func startRecording() { recorded.withLock { $0 = [] } }

    /// The records so far, without stopping.
    public static func snapshot() -> [Record] { recorded.withLock { $0 ?? [] } }

    public static func stopRecording() -> [Record] { recorded.withLock { let all = $0 ?? []; $0 = nil; return all } }

    public static func begin(_ stage: ReaderStage, tag: String = "") -> Interval {
        let id = signposter.makeSignpostID()
        let state: OSSignpostIntervalState = switch stage {
        case .select: signposter.beginInterval("select", id: id, "\(tag, privacy: .public)")
        case .load: signposter.beginInterval("load", id: id, "\(tag, privacy: .public)")
        case .prepare: signposter.beginInterval("prepare", id: id, "\(tag, privacy: .public)")
        case .webLoad: signposter.beginInterval("webLoad", id: id, "\(tag, privacy: .public)")
        case .bodyVisible: signposter.beginInterval("bodyVisible", id: id, "\(tag, privacy: .public)")
        }
        return Interval(stage: stage, tag: tag, state: state, start: .now)
    }

    public static func end(_ interval: Interval) {
        switch interval.stage {
        case .select: signposter.endInterval("select", interval.state)
        case .load: signposter.endInterval("load", interval.state)
        case .prepare: signposter.endInterval("prepare", interval.state)
        case .webLoad: signposter.endInterval("webLoad", interval.state)
        case .bodyVisible: signposter.endInterval("bodyVisible", interval.state)
        }
        let elapsed = ContinuousClock.now - interval.start
        let ms = Double(elapsed.components.seconds) * 1000 + Double(elapsed.components.attoseconds) / 1e15
        let record = Record(stage: interval.stage, milliseconds: ms, tag: interval.tag)
        recorded.withLock { $0?.append(record) }
    }
}
