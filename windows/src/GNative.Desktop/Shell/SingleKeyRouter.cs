namespace GNative.Desktop.Shell;

/// <summary>What has the keyboard focus, as far as the single keys care.</summary>
public enum KeyFocusTarget
{
    /// <summary>The list, the reader or the window itself.</summary>
    Content,

    /// <summary>A text box, a password box or an editable web view: typing, not commands.</summary>
    TextInput,
}

/// <summary>The kind of window the key arrived in.</summary>
public enum KeyWindowRole
{
    /// <summary>The main window, or a conversation window.</summary>
    Reading,
    Composer,
    Settings,
    Onboarding,

    /// <summary>A popup panel (code HUD, go-to-folder, tray menu).</summary>
    Panel,
}

public readonly record struct KeyContext(KeyWindowRole Window, KeyFocusTarget Focus, bool HasOpenDialog = false, bool ComposerOpen = false)
{
    /// <summary>Single keys work in the list and in the reader: never while typing, never in the composer, a dialog or Settings.</summary>
    public bool AllowsSingleKeys =>
        Window == KeyWindowRole.Reading && Focus == KeyFocusTarget.Content && !HasOpenDialog && !ComposerOpen;
}

/// <summary>
/// Gmail's single keys (<c>c r a f e # j k s u /</c>) and <c>g</c> chords (SingleKeyMonitor.swift). They work only with the Gmail set chosen,
/// in the list and in the reader, never while a text field is being edited, never in the composer, a dialog or Settings. The window code
/// feeds it each key press that reached the content; it answers whether the key was used.
/// </summary>
public sealed class SingleKeyRouter(Func<IShortcutSource> source, MenuCommandCenter center, TimeProvider? time = null)
{
    /// <summary>The second key of a chord must come within this time.</summary>
    public static readonly TimeSpan ChordWindow = TimeSpan.FromSeconds(1.2);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private (ShellStroke Stroke, DateTimeOffset At)? _chordStart;

    /// <summary>
    /// A key press. <paramref name="typed"/> is the character it produced (<c>"e"</c>, <c>"#"</c>, <c>"E"</c> with Shift),
    /// <paramref name="hasCommandModifier"/> is true with Ctrl or Alt held (Shift alone is part of the character).
    /// </summary>
    public bool Handle(string typed, bool hasCommandModifier, KeyContext context)
    {
        ArgumentNullException.ThrowIfNull(typed);
        var shortcuts = source();
        if (!shortcuts.UsesSingleKeys || hasCommandModifier || typed.Length != 1 || !context.AllowsSingleKeys)
        {
            return false;
        }

        // A capital letter is Shift+letter: Gmail's keys are the lower-case ones.
        if (char.IsUpper(typed[0]))
        {
            _chordStart = null;
            return false;
        }

        var stroke = new ShellStroke(typed);
        if (_chordStart is { } start && _time.GetUtcNow() - start.At <= ChordWindow)
        {
            _chordStart = null;
            return shortcuts.Chord(start.Stroke, typed) is { } chorded && center.Perform(chorded);
        }

        _chordStart = null;
        if (shortcuts.IsChordPrefix(stroke))
        {
            _chordStart = (stroke, _time.GetUtcNow());
            return true;
        }

        return shortcuts.SingleKey(stroke) is { } command && center.Perform(command);
    }

    /// <summary>Forgets a half-typed chord (the window lost the focus).</summary>
    public void Reset() => _chordStart = null;
}
