using System.Globalization;
using System.Text;

namespace GNative.Desktop.Shell;

/// <summary>
/// The modifier keys of a shortcut on Windows. The Mac's command key is Ctrl here; its control key has no Windows twin and the
/// shortcut table (Preferences) picks a free combination for it.
/// </summary>
[Flags]
public enum ShellModifiers
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 4,
}

/// <summary>
/// A key and its modifiers. <see cref="Key"/> is one lower-case character as typed without modifiers (<c>"e"</c>, <c>"1"</c>,
/// <c>"#"</c>) or a key name (<see cref="Backspace"/>, <see cref="Enter"/>, <see cref="Delete"/>, <see cref="Escape"/>).
/// </summary>
public readonly record struct ShellStroke
{
    public const string Backspace = "Backspace";
    public const string Enter = "Enter";
    public const string Delete = "Delete";
    public const string Escape = "Escape";

    public ShellStroke(string key, ShellModifiers modifiers = ShellModifiers.None)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        Key = key.Length == 1 ? key.ToLowerInvariant() : key;
        Modifiers = modifiers;
    }

    public string Key { get; }

    public ShellModifiers Modifiers { get; }

    public bool IsNamedKey => Key.Length > 1;

    /// <summary>The text of a menu item's key, as Windows shows it: <c>Ctrl+Shift+R</c>.</summary>
    public string Display()
    {
        var text = new StringBuilder();
        if (Modifiers.HasFlag(ShellModifiers.Ctrl))
        {
            _ = text.Append("Ctrl+");
        }

        if (Modifiers.HasFlag(ShellModifiers.Alt))
        {
            _ = text.Append("Alt+");
        }

        if (Modifiers.HasFlag(ShellModifiers.Shift))
        {
            _ = text.Append("Shift+");
        }

        _ = text.Append(IsNamedKey ? Key : Key.ToUpper(CultureInfo.InvariantCulture));
        return text.ToString();
    }

    public override string ToString() => Display();
}

/// <summary>One binding. A Gmail chord is <c>g</c> then <c>i</c>: <see cref="Stroke"/> is the first key and <see cref="Then"/> the second.</summary>
public sealed record ShellBinding(AppCommand Command, ShellStroke Stroke, string? Then = null)
{
    /// <summary>Single plain keys only apply with the list or the conversation focused, never in a text field.</summary>
    public bool IsSingleKey => Stroke.Modifiers == ShellModifiers.None;
}

/// <summary>
/// What the menus and the single-key router read from the chosen shortcut set (Settings > Shortcuts). The Preferences part builds a
/// <see cref="BindingTable"/> from its three sets (or implements this itself); nothing here depends on how they are stored.
/// </summary>
public interface IShortcutSource
{
    /// <summary>True when plain keys (<c>c r a f e # j k s u /</c> and <c>g</c> chords) are on: the Gmail set.</summary>
    bool UsesSingleKeys { get; }

    /// <summary>The key a menu item shows and claims: the first binding that has a modifier and is not a chord.</summary>
    ShellStroke? MenuStroke(AppCommand command);

    /// <summary>The command of a plain key, or null.</summary>
    AppCommand? SingleKey(ShellStroke stroke);

    /// <summary>The command of a chord (<paramref name="prefix"/> then <paramref name="second"/>), or null.</summary>
    AppCommand? Chord(ShellStroke prefix, string second);

    /// <summary>A key that starts a chord and waits for the second one.</summary>
    bool IsChordPrefix(ShellStroke stroke);

    /// <summary>Whether some command already owns this menu key (a fixed menu item must not take it).</summary>
    bool IsMenuStrokeBound(ShellStroke stroke);
}

/// <summary>An <see cref="IShortcutSource"/> over a list of bindings (one shortcut set).</summary>
public sealed class BindingTable : IShortcutSource
{
    private readonly IReadOnlyList<ShellBinding> _bindings;

    public BindingTable(IEnumerable<ShellBinding> bindings, bool usesSingleKeys)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        _bindings = [.. bindings];
        UsesSingleKeys = usesSingleKeys;
    }

    public IReadOnlyList<ShellBinding> Bindings => _bindings;

    public bool UsesSingleKeys { get; }

    public ShellStroke? MenuStroke(AppCommand command) =>
        _bindings.FirstOrDefault(binding => binding.Command == command && binding.Stroke.Modifiers != ShellModifiers.None && binding.Then is null)?.Stroke;

    public AppCommand? SingleKey(ShellStroke stroke) =>
        _bindings.FirstOrDefault(binding => binding.Stroke == stroke && binding.Then is null)?.Command;

    public AppCommand? Chord(ShellStroke prefix, string second) =>
        _bindings.FirstOrDefault(binding => binding.Stroke == prefix && binding.Then == second)?.Command;

    public bool IsChordPrefix(ShellStroke stroke) => _bindings.Any(binding => binding.Then is not null && binding.Stroke == stroke);

    public bool IsMenuStrokeBound(ShellStroke stroke) =>
        _bindings.Any(binding => binding.Then is null && binding.Stroke.Modifiers != ShellModifiers.None && binding.Stroke == stroke);

    /// <summary>
    /// Menu keys that Windows or the app's fixed menus already use. A binding on one of these is a clash:
    /// Ctrl+C/V/X/A/Z/Y belong to text fields, Ctrl+W and Alt+F4 close windows, Ctrl+P prints, Ctrl+O opens in a window,
    /// Ctrl+K opens search and Ctrl+, opens Settings.
    /// </summary>
    public static IReadOnlySet<ShellStroke> Reserved { get; } = new HashSet<ShellStroke>
    {
        new("c", ShellModifiers.Ctrl), new("v", ShellModifiers.Ctrl), new("x", ShellModifiers.Ctrl), new("a", ShellModifiers.Ctrl),
        new("z", ShellModifiers.Ctrl), new("y", ShellModifiers.Ctrl), new("w", ShellModifiers.Ctrl), new("p", ShellModifiers.Ctrl),
        new("o", ShellModifiers.Ctrl), new("k", ShellModifiers.Ctrl), new(",", ShellModifiers.Ctrl), new("F4", ShellModifiers.Alt),
    };

    /// <summary>Two commands on the same menu key, or a command on a reserved one. Empty when the set is clean.</summary>
    public IReadOnlyList<ShellStroke> Collisions()
    {
        var seen = new Dictionary<ShellStroke, AppCommand>();
        var clashes = new List<ShellStroke>();
        foreach (var binding in _bindings.Where(binding => binding.Stroke.Modifiers != ShellModifiers.None && binding.Then is null))
        {
            if (seen.TryGetValue(binding.Stroke, out var existing) && existing != binding.Command)
            {
                clashes.Add(binding.Stroke);
            }

            seen[binding.Stroke] = binding.Command;
            if (Reserved.Contains(binding.Stroke))
            {
                clashes.Add(binding.Stroke);
            }
        }

        return clashes;
    }
}
