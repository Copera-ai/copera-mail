using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Mail;

namespace GNative.Desktop.Services;

/// <summary>
/// Marks the conversation the user opens as read, by the "Mark as read" setting, whatever way it was opened: a click, the keys, a search
/// result or a notification. Putting a saved route back at launch is not an opening and never marks anything (AutoReadController.swift).
/// </summary>
public sealed class AutoReadController
{
    private readonly Func<ThreadKey?> _focused;
    private readonly Func<ThreadKey, bool?> _isUnread;
    private readonly Action<IReadOnlyList<ThreadKey>> _mark;
    private readonly TimeProvider _time;
    private CancellationTokenSource? _pending;

    public AutoReadController(Func<ThreadKey?> focused, Func<ThreadKey, bool?> isUnread, Action<IReadOnlyList<ThreadKey>> mark, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(focused);
        ArgumentNullException.ThrowIfNull(isUnread);
        ArgumentNullException.ThrowIfNull(mark);
        _focused = focused;
        _isUnread = isUnread;
        _mark = mark;
        _time = time ?? TimeProvider.System;
    }

    public MarkReadPolicy Policy { get; set; } = MarkReadPolicy.Immediately;

    /// <summary>Used when <see cref="Policy"/> is <see cref="MarkReadPolicy.AfterDelay"/>.</summary>
    public TimeSpan Delay { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>"Only in window": the app has to be in front.</summary>
    public Func<bool> IsAppActive { get; set; } = static () => true;

    /// <summary>Set while the app itself selects a thread without the user opening it (a restored route).</summary>
    public bool IsSuppressed { get; set; }

    /// <summary>Call when the open conversation changes.</summary>
    public void FocusChanged()
    {
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = null;
        if (IsSuppressed || _focused() is not { } key || !IsUnread(key))
        {
            return;
        }

        switch (Policy)
        {
            case MarkReadPolicy.Immediately:
                _mark([key]);
                break;
            case MarkReadPolicy.OnlyInWindow:
                if (IsAppActive())
                {
                    _mark([key]);
                }

                break;
            case MarkReadPolicy.AfterDelay:
                var source = new CancellationTokenSource();
                _pending = source;
                _ = WaitAndMarkAsync(key, Delay < TimeSpan.Zero ? TimeSpan.Zero : Delay, source.Token);
                break;
            case MarkReadPolicy.Manually:
            default:
                break;
        }
    }

    private async Task WaitAndMarkAsync(ThreadKey key, TimeSpan delay, CancellationToken token)
    {
        try
        {
            await Task.Delay(delay, _time, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!token.IsCancellationRequested && _focused() == key && IsUnread(key))
        {
            _mark([key]);
        }
    }

    /// <summary>An unread row, or a conversation whose row is not in the list (a notification for mail that is not loaded yet): marking an already read one is a no-op downstream.</summary>
    private bool IsUnread(ThreadKey key) => _isUnread(key) ?? true;
}
