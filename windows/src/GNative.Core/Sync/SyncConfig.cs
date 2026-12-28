using GNative.Core.Model;

namespace GNative.Core.Sync;

/// <summary>
/// How the background prefetch of message bodies behaves. The delegates are read on every round, so a Settings switch or a battery
/// change takes effect at once.
/// </summary>
public sealed record PrefetchPolicy
{
    /// <summary>The "Download messages in the background" setting.</summary>
    public Func<bool> IsEnabled { get; init; } = static () => true;

    /// <summary><c>false</c> on a low battery or in battery saver (the app decides; the engine only asks).</summary>
    public Func<bool> EnvironmentAllows { get; init; } = static () => true;

    /// <summary>The prefetch stops once the blob cache holds this many bytes; <c>null</c> means no limit.</summary>
    public long? CacheLimitBytes { get; init; }

    /// <summary>Threads downloaded at the same time.</summary>
    public int Concurrency { get; init; } = 4;

    /// <summary>Threads picked per round.</summary>
    public int BatchSize { get; init; } = 8;

    /// <summary>How long the prefetch stays quiet after the user last scrolled or paged.</summary>
    public TimeSpan QuietPeriod { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>How often a paused prefetch looks again.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>First wait after the server throttles; doubles up to <see cref="MaxBackoff"/>.</summary>
    public TimeSpan Backoff { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(900);

    /// <summary>Threads a fresh sync pulls in full, right away, before it announces them; a bigger catch-up leaves the bodies to the prefetch.</summary>
    public int NewMailFullLimit { get; init; } = 25;

    /// <summary>A new Inbox message larger than this (by its size estimate) is not downloaded on arrival; opening it downloads it.</summary>
    public int NewMailFullMaxBytes { get; init; } = 10_000_000;
}

/// <summary>The knobs of one account's sync engine.</summary>
public sealed record SyncConfig
{
    /// <summary>Polling interval: the safety net under IDLE, which brings changes in seconds while the connection lives.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Wait between a user action and its upload: consecutive actions share a batch and Undo inside it never touches the network.</summary>
    public TimeSpan FlushDelay { get; init; } = TimeSpan.FromSeconds(0.75);

    /// <summary>First wait after a transient upload failure; doubles up to <see cref="MaxFlushBackoff"/>.</summary>
    public TimeSpan FlushBackoff { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan MaxFlushBackoff { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Attempts at an action before it is reverted.</summary>
    public int MaxActionAttempts { get; init; } = 8;

    public TimeSpan SendBackoff { get; init; } = TimeSpan.FromSeconds(5);

    public int MaxSendAttempts { get; init; } = 5;

    /// <summary>A scheduled send that goes out this long after its time is reported as late.</summary>
    public TimeSpan LateSendThreshold { get; init; } = TimeSpan.FromSeconds(300);

    public TimeSpan DraftsInterval { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Newest Inbox messages whose headers the first sync stores before anything else (first paint).</summary>
    public int FirstPaintCount { get; init; } = 100;

    /// <summary>UIDs per UID FETCH of the All Mail backfill.</summary>
    public int BackfillBatch { get; init; } = 500;

    /// <summary>FETCH commands pipelined in one backfill step; between steps the connection is free for the user's own requests.</summary>
    public int BackfillWindows { get; init; } = 4;

    /// <summary>Whether the All Mail backfill runs after the first paint (tests turn it off to look at the first paint alone).</summary>
    public bool BackfillEnabled { get; init; } = true;

    /// <summary>How often the local UIDs are compared with the server's to find expunged messages (and Trash and Spam are diffed).</summary>
    public TimeSpan SweepInterval { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Keep an IDLE connection on the Inbox (off in tests that do not exercise it).</summary>
    public bool IdleEnabled { get; init; } = true;

    /// <summary>Bytes of a new message read to find a login code (the whole message when it is smaller).</summary>
    public int CodePrefixBytes { get; init; } = 16_384;

    /// <summary>How long finished journal entries (applied, reverted, cancelled) are kept for Undo.</summary>
    public TimeSpan JournalRetention { get; init; } = TimeSpan.FromHours(1);

    public TimeSpan JournalPruneInterval { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>A cycle that finds nothing republishes "synced" only when the last published time is older than this.</summary>
    public TimeSpan QuietStatusInterval { get; init; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// A sync cycle that has done nothing (no event, no thread stored) for this long is abandoned and reported as failed, so "Syncing..."
    /// can never stay on for good. A slow cycle that keeps working is never cut.
    /// </summary>
    public TimeSpan CycleStallDeadline { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>Hard limit of one user-triggered load (a mailbox's first page); after it the call fails visibly.</summary>
    public TimeSpan OperationDeadline { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Opening a conversation (its bodies) gives up sooner: the reader shows what the store has instead of waiting on retries.</summary>
    public TimeSpan ThreadOpenDeadline { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>A cycle that found nothing still refreshes the mailbox counts (STATUS) when the last refresh is older than this.</summary>
    public TimeSpan CountsInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>User labels are asked less often than the system mailboxes: one STATUS round trip each.</summary>
    public TimeSpan LabelCountsInterval { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>The background download of bodies nobody opened yet.</summary>
    public PrefetchPolicy Prefetch { get; init; } = new();

    /// <summary>Receives log lines. They carry counts, ids and error kinds, never an address, a subject or a body. <c>null</c> logs nothing.</summary>
    public Action<string>? Log { get; init; }

    /// <summary>The polling interval, clamped to the 30 to 60 s the plan allows.</summary>
    public SyncConfig WithPollInterval(TimeSpan interval) =>
        this with { PollInterval = TimeSpan.FromTicks(Math.Clamp(interval.Ticks, TimeSpan.FromSeconds(30).Ticks, TimeSpan.FromSeconds(60).Ticks)) };
}
