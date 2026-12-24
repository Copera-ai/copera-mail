using GNative.Core.Preferences;

namespace GNative.Core.Tests.Preferences;

// Ported from the ShortcutTests suite of PreferencesTests.swift, plus the Windows mapping (WindowsKeys), which has no Swift counterpart.
public class ShortcutTests
{
    public static TheoryData<ShortcutSet> Sets => new() { ShortcutSet.Gnative, ShortcutSet.AppleMail, ShortcutSet.Gmail };

    [Theory]
    [MemberData(nameof(Sets))]
    public void NoTwoBindingsShareAKeyInASet(ShortcutSet set)
    {
        var bindings = ShortcutTable.Bindings(set);
        var seen = new HashSet<BindingKey>();
        foreach (var binding in bindings)
        {
            Assert.True(seen.Add(binding.LookupKey), $"{set} repeats {binding.Stroke}");
        }

        // A key that starts a chord cannot also be a command by itself.
        foreach (var prefix in ShortcutTable.ChordPrefixes(set))
        {
            Assert.DoesNotContain(bindings, binding => binding.Stroke == prefix && binding.Then is null);
        }
    }

    [Fact]
    public void EverySetHasTheAccountKeys()
    {
        foreach (var set in Enum.GetValues<ShortcutSet>())
        {
            for (var number = 1; number <= 9; number++)
            {
                Assert.Equal(
                    ShortcutCommand.SwitchAccount(number),
                    ShortcutTable.Command(new KeyStroke(number.ToString(System.Globalization.CultureInfo.InvariantCulture), KeyModifiers.Control), null, set));
            }

            Assert.Equal(ShortcutCommand.ShowAllAccounts, ShortcutTable.Command(new KeyStroke("0", KeyModifiers.Control), null, set));
        }
    }

    [Fact]
    public void TheGmailSetHasTheLegacyKeysAndGnativeHasNoSingleKeys()
    {
        (string Key, ShortcutCommand Command)[] gmail =
        [
            ("c", ShortcutCommand.NewMessage), ("r", ShortcutCommand.Reply), ("a", ShortcutCommand.ReplyAll), ("f", ShortcutCommand.Forward),
            ("e", ShortcutCommand.Archive), ("#", ShortcutCommand.Trash), ("j", ShortcutCommand.NextConversation),
            ("k", ShortcutCommand.PreviousConversation), ("s", ShortcutCommand.Star), ("u", ShortcutCommand.MarkUnread),
            ("/", ShortcutCommand.MessageSearch),
        ];
        foreach (var (key, command) in gmail)
        {
            Assert.Equal(command, ShortcutTable.Command(new KeyStroke(key), null, ShortcutSet.Gmail));
        }

        Assert.Equal(ShortcutCommand.GoInbox, ShortcutTable.Command(new KeyStroke("g"), "i", ShortcutSet.Gmail));
        Assert.Null(ShortcutTable.Command(new KeyStroke("R"), null, ShortcutSet.Gmail));
        Assert.DoesNotContain(ShortcutTable.Bindings(ShortcutSet.Gnative), binding => binding.IsSingleKey);
        Assert.DoesNotContain(ShortcutTable.Bindings(ShortcutSet.AppleMail), binding => binding.IsSingleKey);
    }

    [Theory]
    [MemberData(nameof(Sets))]
    public void NoTwoBindingsShareAStrokeOnWindows(ShortcutSet set)
    {
        var seen = new HashSet<(WindowsStroke, string?)>();
        foreach (var (binding, stroke) in WindowsKeys.Bindings(set))
        {
            Assert.True(seen.Add((stroke, binding.Then)), $"{set} repeats {stroke}");
        }
    }

    [Fact]
    public void TheWindowsStrokesUseCtrlAndKeepTheAccountKeys()
    {
        static string Text(ShortcutCommand command, ShortcutSet set) =>
            WindowsKeys.Map(ShortcutTable.Bindings(set).First(binding => binding.Command == command)).ToString();

        Assert.Equal("Ctrl+N", Text(ShortcutCommand.NewMessage, ShortcutSet.Gnative));
        Assert.Equal("Ctrl+Shift+R", Text(ShortcutCommand.ReplyAll, ShortcutSet.Gnative));
        Assert.Equal("Ctrl+Alt+A", Text(ShortcutCommand.Archive, ShortcutSet.Gnative));
        Assert.Equal("Ctrl+Delete", Text(ShortcutCommand.Trash, ShortcutSet.Gnative));
        Assert.Equal("Ctrl+K", Text(ShortcutCommand.MessageSearch, ShortcutSet.Gnative));
        Assert.Equal("Ctrl+Alt+1", Text(ShortcutCommand.GoInbox, ShortcutSet.Gnative));
        Assert.Equal("Ctrl+1", Text(ShortcutCommand.SwitchAccount(1), ShortcutSet.Gnative));
        Assert.Equal("Ctrl+0", Text(ShortcutCommand.ShowAllAccounts, ShortcutSet.Gnative));
        Assert.Equal("Ctrl+]", Text(ShortcutCommand.NextConversation, ShortcutSet.AppleMail));
        var chord = ShortcutTable.Bindings(ShortcutSet.Gmail).First(binding => binding.Then == "i");
        Assert.Equal(["G", "I"], WindowsKeys.Chips(chord));
        Assert.Equal(["J"], WindowsKeys.Chips(ShortcutTable.Bindings(ShortcutSet.Gmail).First(binding => binding.Command == ShortcutCommand.NextConversation && binding.IsSingleKey)));
    }
}
