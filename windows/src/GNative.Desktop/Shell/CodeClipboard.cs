namespace GNative.Desktop.Shell;

/// <summary>The clipboard as the sign-in code needs it. The app implements it over the Windows clipboard.</summary>
public interface IClipboardPort
{
    /// <summary>Changes with every copy (the clipboard sequence number), so "nothing else was copied since" is a comparison.</summary>
    long ChangeCount { get; }

    /// <summary>Puts text on the clipboard, kept out of the clipboard history and the cloud sync (a code is a secret).</summary>
    void SetSensitiveText(string text);

    void Clear();
}

/// <summary>
/// Puts a sign-in code on the clipboard and, when the preference is on, clears it 90 seconds later (only if nothing else was copied
/// in the meantime).
/// </summary>
public sealed class CodeClipboard(IClipboardPort clipboard, TimeProvider? time = null) : IDisposable
{
    public static readonly TimeSpan ClearAfter = TimeSpan.FromSeconds(90);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private ITimer? _pending;

    public void Copy(string code, bool clearAfter)
    {
        ArgumentNullException.ThrowIfNull(code);
        clipboard.SetSensitiveText(code);
        _pending?.Dispose();
        _pending = null;
        if (!clearAfter)
        {
            return;
        }

        var count = clipboard.ChangeCount;
        _pending = _time.CreateTimer(
            _ =>
            {
                if (clipboard.ChangeCount == count)
                {
                    clipboard.Clear();
                }
            },
            null,
            ClearAfter,
            Timeout.InfiniteTimeSpan);
    }

    public void Dispose() => _pending?.Dispose();
}
