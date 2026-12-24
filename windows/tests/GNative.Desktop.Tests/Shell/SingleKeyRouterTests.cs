using GNative.Desktop.Shell;

namespace GNative.Desktop.Tests.Shell;

/// <summary>SingleKeyMonitor.swift had no test of its own; the behaviour is pinned here (focus rules, chords, Gmail set only).</summary>
public class SingleKeyRouterTests
{
    private static readonly KeyContext Reading = new(KeyWindowRole.Reading, KeyFocusTarget.Content);

    private sealed class Rig
    {
        public Rig(IShortcutSource? set = null)
        {
            Clock = new ManualClock();
            Center = new MenuCommandCenter();
            Router = new SingleKeyRouter(() => set ?? DefaultShortcuts.Gmail(), Center, Clock);
            foreach (var command in new[] { AppCommand.Archive, AppCommand.Reply, AppCommand.GoInbox, AppCommand.GoStarred, AppCommand.NewMessage, AppCommand.Trash })
            {
                var captured = command;
                Center.Register(command, () => Ran.Add(captured.Id));
            }
        }

        public ManualClock Clock { get; }

        public MenuCommandCenter Center { get; }

        public SingleKeyRouter Router { get; }

        public List<string> Ran { get; } = [];
    }

    [Fact]
    public void AGmailKeyRunsItsCommand()
    {
        var rig = new Rig();
        Assert.True(rig.Router.Handle("e", false, Reading));
        Assert.True(rig.Router.Handle("#", false, Reading));
        Assert.Equal(["archive", "trash"], rig.Ran);
    }

    [Fact]
    public void ACommandWithNoHandlerLeavesTheKeyAlone()
    {
        var rig = new Rig();
        Assert.False(rig.Router.Handle("s", false, Reading)); // star: nothing registered
        Assert.Empty(rig.Ran);
    }

    [Fact]
    public void OtherSetsHaveNoSingleKeys()
    {
        var rig = new Rig(DefaultShortcuts.Gnative());
        Assert.False(rig.Router.Handle("e", false, Reading));
        Assert.Empty(rig.Ran);
    }

    [Theory]
    [InlineData(KeyWindowRole.Composer, KeyFocusTarget.Content, false, false)]
    [InlineData(KeyWindowRole.Settings, KeyFocusTarget.Content, false, false)]
    [InlineData(KeyWindowRole.Onboarding, KeyFocusTarget.Content, false, false)]
    [InlineData(KeyWindowRole.Panel, KeyFocusTarget.Content, false, false)]
    [InlineData(KeyWindowRole.Reading, KeyFocusTarget.TextInput, false, false)]
    [InlineData(KeyWindowRole.Reading, KeyFocusTarget.Content, true, false)]
    [InlineData(KeyWindowRole.Reading, KeyFocusTarget.Content, false, true)]
    public void NeverWhileTypingOrInTheComposerADialogOrSettings(KeyWindowRole window, KeyFocusTarget focus, bool dialog, bool composerOpen)
    {
        var rig = new Rig();
        Assert.False(rig.Router.Handle("e", false, new KeyContext(window, focus, dialog, composerOpen)));
        Assert.Empty(rig.Ran);
    }

    [Fact]
    public void AKeyWithCtrlOrAltIsNotASingleKey()
    {
        var rig = new Rig();
        Assert.False(rig.Router.Handle("e", true, Reading));
        Assert.Empty(rig.Ran);
    }

    [Fact]
    public void ACapitalLetterIsShiftPlusTheLetterAndNotGmailsKey()
    {
        var rig = new Rig();
        Assert.False(rig.Router.Handle("E", false, Reading));
        Assert.Empty(rig.Ran);
    }

    [Fact]
    public void OnlyOneCharacterAtATime()
    {
        var rig = new Rig();
        Assert.False(rig.Router.Handle("ee", false, Reading));
        Assert.False(rig.Router.Handle(string.Empty, false, Reading));
    }

    [Fact]
    public void AGChordGoesToTheMailbox()
    {
        var rig = new Rig();
        Assert.True(rig.Router.Handle("g", false, Reading)); // waits
        Assert.Empty(rig.Ran);
        Assert.True(rig.Router.Handle("i", false, Reading));
        Assert.True(rig.Router.Handle("g", false, Reading));
        Assert.True(rig.Router.Handle("s", false, Reading));
        Assert.Equal(["goInbox", "goStarred"], rig.Ran);
    }

    [Fact]
    public void AChordThatTakesTooLongIsAPlainKey()
    {
        var rig = new Rig();
        Assert.True(rig.Router.Handle("g", false, Reading));
        rig.Clock.Advance(TimeSpan.FromSeconds(1.5));
        // The second key is now a key of its own ("i" has no single-key command), and "g" starts a chord again.
        Assert.False(rig.Router.Handle("i", false, Reading));
        Assert.Empty(rig.Ran);
    }

    [Fact]
    public void AWrongSecondKeyEndsTheChordWithoutRunningAnything()
    {
        var rig = new Rig();
        Assert.True(rig.Router.Handle("g", false, Reading));
        Assert.False(rig.Router.Handle("x", false, Reading));
        Assert.False(rig.Router.Handle("i", false, Reading));
        Assert.Empty(rig.Ran);
    }

    [Fact]
    public void ResetForgetsAHalfTypedChord()
    {
        var rig = new Rig();
        Assert.True(rig.Router.Handle("g", false, Reading));
        rig.Router.Reset();
        Assert.False(rig.Router.Handle("i", false, Reading));
        Assert.Empty(rig.Ran);
    }

    [Fact]
    public void TheSetIsReadOnEveryKeyPress()
    {
        IShortcutSource current = DefaultShortcuts.Gnative();
        var center = new MenuCommandCenter();
        var ran = 0;
        center.Register(AppCommand.Archive, () => ran++);
        var router = new SingleKeyRouter(() => current, center, new ManualClock());
        Assert.False(router.Handle("e", false, Reading));
        current = DefaultShortcuts.Gmail();
        Assert.True(router.Handle("e", false, Reading));
        Assert.Equal(1, ran);
    }
}
