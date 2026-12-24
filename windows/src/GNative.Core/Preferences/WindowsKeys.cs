using System.Globalization;
using System.Text;

namespace GNative.Core.Preferences;

/// <summary>A key chord as Windows names it ("Ctrl+Shift+R"). <see cref="Key"/> is upper case, or a name such as "Delete".</summary>
public readonly record struct WindowsStroke(string Key, bool Ctrl = false, bool Alt = false, bool Shift = false)
{
    public override string ToString()
    {
        var text = new StringBuilder();
        if (Ctrl)
        {
            text.Append("Ctrl+");
        }

        if (Alt)
        {
            text.Append("Alt+");
        }

        if (Shift)
        {
            text.Append("Shift+");
        }

        return text.Append(Key).ToString();
    }
}

/// <summary>
/// The shared shortcut table speaks in the Mac's modifiers. On Windows the Command key is Ctrl; the Option key is Alt. A shortcut that
/// uses Command and Control together (Archive) becomes Ctrl+Alt, because Ctrl alone is taken. Ctrl+1 to Ctrl+9 and Ctrl+0 switch
/// accounts (the rail), so the "go to mailbox" digits move to Ctrl+Alt+1 to Ctrl+Alt+7. Message Search is Ctrl+K, as the search box
/// says, and Move to Trash is Ctrl+Delete. No two commands of a set share a stroke (a test checks every set).
/// </summary>
public static class WindowsKeys
{
    public static WindowsStroke Map(ShortcutBinding binding)
    {
        var stroke = binding.Stroke;
        var modifiers = stroke.Modifiers;
        var command = modifiers.HasFlag(KeyModifiers.Command);
        var control = modifiers.HasFlag(KeyModifiers.Control);
        var option = modifiers.HasFlag(KeyModifiers.Option);
        var shift = modifiers.HasFlag(KeyModifiers.Shift);
        var key = Name(stroke.Key);

        if (binding.Command.Kind == ShortcutCommandKind.MessageSearch && command)
        {
            return new WindowsStroke("K", Ctrl: true);
        }

        if (command && control)
        {
            return new WindowsStroke(key, Ctrl: true, Alt: true, Shift: shift);
        }

        if (command && !option && !shift && stroke.Key.Length == 1 && char.IsAsciiDigit(stroke.Key[0]))
        {
            // The Mac's mailbox digits would collide with the account digits.
            return new WindowsStroke(key, Ctrl: true, Alt: true);
        }

        return new WindowsStroke(key, Ctrl: command || control, Alt: option, Shift: shift);
    }

    /// <summary>The chips of a binding: "Ctrl+Shift+R", or "G" and "I" for a Gmail chord.</summary>
    public static IReadOnlyList<string> Chips(ShortcutBinding binding) =>
        binding.Then is { } then ? [Map(binding).ToString(), then.ToUpperInvariant()] : [Map(binding).ToString()];

    /// <summary>Every binding of the set with its Windows stroke, in table order.</summary>
    public static IReadOnlyList<(ShortcutBinding Binding, WindowsStroke Stroke)> Bindings(ShortcutSet set) =>
        [.. ShortcutTable.Bindings(set).Select(binding => (binding, Map(binding)))];

    private static string Name(string key) => key switch
    {
        "⌫" => "Delete",
        _ => key.ToUpper(CultureInfo.InvariantCulture),
    };
}
