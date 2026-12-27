using System.Globalization;
using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Mail;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Settings;

/// <summary>"N of M" of a download in flight.</summary>
public readonly record struct MailboxDownload(int Done, int Total);

/// <summary>
/// What an account's Settings page shows about its mailbox: the server's totals, the header download and the last sync. Plain numbers
/// only; <see cref="AccountMailboxText"/> turns them into the page's words (AccountMailboxSummary.swift).
/// </summary>
public sealed record AccountMailboxSummary
{
    /// <summary>Messages in All Mail as the server last said (IMAP STATUS); null before the first answer.</summary>
    public int? AllMailMessages { get; init; }

    public int? InboxMessages { get; init; }

    public int? InboxUnread { get; init; }

    /// <summary>Message headers kept in the local store.</summary>
    public int DownloadedMessages { get; init; }

    public MailboxDownload? Download { get; init; }

    public DateTimeOffset? LastSync { get; init; }

    /// <summary>Cached message bodies and attachments on this PC; null when not measured.</summary>
    public long? StorageBytes { get; init; }
}

/// <summary>The words of the Mailbox card: full numbers with the culture's grouping (no "k" compaction), "—" while unknown.</summary>
public sealed record AccountMailboxText
{
    public const string Unknown = "—";

    public AccountMailboxText(AccountMailboxSummary summary, DateTimeOffset now, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var locale = culture ?? CultureInfo.CurrentCulture;
        string Grouped(int value) => Counts.Grouped(value, locale);

        Messages = summary.AllMailMessages is { } total
            ? (total == 1 ? "1 message" : $"{Grouped(total)} messages")
            : Unknown;
        Inbox = summary is { InboxUnread: { } unread, InboxMessages: { } inbox }
            ? $"{Grouped(unread)} unread of {Grouped(inbox)}"
            : Unknown;
        if (summary.Download is { } download)
        {
            Downloaded = $"Downloading… {Grouped(download.Done)} of {Grouped(download.Total)}";
        }
        else if (summary.AllMailMessages is { } all)
        {
            Downloaded = summary.DownloadedMessages >= all ? "All headers downloaded" : $"{Grouped(summary.DownloadedMessages)} of {Grouped(all)} headers";
        }
        else
        {
            Downloaded = Unknown;
        }

        LastSynced = summary.LastSync is { } last ? Relative(last, now) : Unknown;
        Storage = summary.StorageBytes is { } bytes ? ByteText.Text(bytes) : null;
    }

    public string Messages { get; }

    public string Inbox { get; }

    public string Downloaded { get; }

    public string LastSynced { get; }

    /// <summary>Null when the storage was not measured: the row is left out.</summary>
    public string? Storage { get; }

    /// <summary>"Just now" under a minute, then "2 minutes ago", "3 hours ago", "1 day ago" and so on.</summary>
    internal static string Relative(DateTimeOffset last, DateTimeOffset now)
    {
        var elapsed = now - last;
        if (elapsed.Duration() < TimeSpan.FromSeconds(60))
        {
            return "Just now";
        }

        static string Ago(long count, string unit) => count == 1 ? $"1 {unit} ago" : $"{count} {unit}s ago";
        return elapsed switch
        {
            { TotalMinutes: < 0 } => "Just now",
            { TotalHours: < 1 } => Ago((long)elapsed.TotalMinutes, "minute"),
            { TotalDays: < 1 } => Ago((long)elapsed.TotalHours, "hour"),
            { TotalDays: < 7 } => Ago((long)elapsed.TotalDays, "day"),
            { TotalDays: < 30 } => Ago((long)(elapsed.TotalDays / 7), "week"),
            { TotalDays: < 365 } => Ago((long)(elapsed.TotalDays / 30), "month"),
            _ => Ago((long)(elapsed.TotalDays / 365), "year"),
        };
    }
}

/// <summary>
/// The Mailbox card's state: reads the summary once with the storage, then again after each burst of updates (at most about three
/// times a second; the storage keeps its first reading, a scan of the blobs is not repeated on every event).
/// </summary>
public sealed class AccountMailboxModel : ObservableObject, IDisposable
{
    /// <summary>How long a burst of updates is gathered before the next reading.</summary>
    public static readonly TimeSpan Throttle = TimeSpan.FromMilliseconds(300);

    private readonly IAccountAdmin _admin;
    private readonly AccountId _account;
    private readonly TimeProvider _time;
    private readonly TimeSpan _throttle;
    private readonly CancellationTokenSource _stop = new();
    private AccountMailboxSummary? _summary;
    private int _refreshing;
    private int _disposed;

    public AccountMailboxModel(IAccountAdmin admin, AccountId account, TimeProvider? time = null, TimeSpan? throttle = null)
    {
        ArgumentNullException.ThrowIfNull(admin);
        _admin = admin;
        _account = account;
        _time = time ?? TimeProvider.System;
        _throttle = throttle ?? Throttle;
    }

    /// <summary>The last reading; null before the first one (every row then shows "—").</summary>
    public AccountMailboxSummary? Summary
    {
        get => _summary;
        private set => Set(ref _summary, value);
    }

    public AccountMailboxText Text => new(Summary ?? new AccountMailboxSummary(), _time.GetUtcNow());

    /// <summary>Reads once, then follows the updates until <see cref="Dispose"/>.</summary>
    public async Task FollowAsync()
    {
        var token = _stop.Token;
        try
        {
            Summary = await _admin.MailboxSummaryAsync(_account, includeStorage: true).ConfigureAwait(false);
            await foreach (var moved in _admin.MailboxUpdatesAsync(_account, token).ConfigureAwait(false))
            {
                if (moved == _account && Interlocked.CompareExchange(ref _refreshing, 1, 0) == 0)
                {
                    _ = RefreshAfterBurstAsync(token);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The page went away.
        }
    }

    private async Task RefreshAfterBurstAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(_throttle, _time, token).ConfigureAwait(false);
            var next = await _admin.MailboxSummaryAsync(_account, includeStorage: false).ConfigureAwait(false);
            if (next is not null)
            {
                Summary = next with { StorageBytes = _summary?.StorageBytes };
            }
        }
        catch (OperationCanceledException)
        {
            // The page went away.
        }
        finally
        {
            _ = Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _stop.Cancel();
            _stop.Dispose();
        }
    }
}
