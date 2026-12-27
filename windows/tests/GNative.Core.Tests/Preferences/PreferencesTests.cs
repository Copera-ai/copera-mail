using GNative.Core.Mail;
using GNative.Core.Preferences;

namespace GNative.Core.Tests.Preferences;

// Ported from Tests/GNCoreTests/Preferences/PreferencesTests.swift (PreferencesStorageTests, PreferencesStoreTests).
public class PreferencesStorageTests
{
    private static string Key(string panel) => PreferencesStorage.Key(panel);

    [Fact]
    public void TheBannerActionKeepsMarkReadAndFallsBackOnUnknownValues()
    {
        var read = TolerantCoding.Decode(new NotificationPreferences(), "{\"bannerAction\":\"markRead\",\"enabled\":false}");
        Assert.Equal(BannerAction.MarkRead, read.BannerAction);
        Assert.False(read.Enabled);
        Assert.Contains("\"markRead\"", TolerantCoding.Encode(read), StringComparison.Ordinal);
        var unknown = TolerantCoding.Decode(new NotificationPreferences(), "{\"bannerAction\":\"snooze\",\"enabled\":false}");
        Assert.Equal(BannerAction.Archive, unknown.BannerAction);
        Assert.False(unknown.Enabled);
    }

    [Fact]
    public void TheDefaultsMatchTheLegacyCaptures()
    {
        var prefs = new AppPreferences();
        Assert.True(prefs.General.GroupIntoConversations && prefs.General.PlaySoundEffects);
        Assert.True(prefs.General.DefaultEmailReader is null && prefs.General.ComposeFrom == ComposeFrom.Automatic);
        Assert.True(prefs.Appearance.TextSize.Step == 1 && prefs.Appearance.UseDarkBackgroundsForMessages);
        Assert.True(prefs.Appearance.Theme == AppTheme.System && prefs.Appearance.ListDensity == ListDensity.Standard);
        Assert.True(prefs.List.LeftEdgeSwipe == SwipeKind.MarkUnread && prefs.List.SecondaryLeftEdgeSwipe == SwipeKind.Star);
        Assert.True(prefs.List.RightEdgeSwipe == SwipeKind.Archive && prefs.List.SecondaryRightEdgeSwipe == SwipeKind.Trash);
        Assert.True(prefs.List.NextSelection == NextSelection.RowBelow && prefs.List.Favorites == FavoriteMailbox.Factory);
        Assert.True(prefs.Reading.ConversationOrder == ConversationOrder.OldestFirst && prefs.Reading.PreventTracking && !prefs.Reading.PreventRemoteImages);
        Assert.True(prefs.Writing.UndoSend == UndoSendDelay.Seconds5 && prefs.Writing.SelectionQuoting == SelectionQuoting.AskMe);
        Assert.True(prefs.Notifications.Enabled && prefs.Notifications.BannerAction == BannerAction.Archive && !prefs.Notifications.Schedule.Enabled);
        Assert.True(!prefs.Ai.Enabled && prefs.Shortcuts.Set == ShortcutSet.Gnative);
        Assert.True(prefs.Advanced.AdaptiveCacheManagement && !prefs.Advanced.ClientSideSnoozing);
        Assert.Equal(NotifyScope.Inbox, new AccountPreferences().Notify);
    }

    [Fact]
    public void TheAdvancedPanelSavedBeforeBackgroundDownloadsKeepsItsValuesAndTurnsItOn()
    {
        const string old = """{"verboseLogging":true,"clientSideSnoozing":true,"adaptiveCacheManagement":false}""";
        var advanced = TolerantCoding.Decode(new AdvancedPreferences(), old);
        Assert.True(advanced.VerboseLogging && advanced.ClientSideSnoozing && !advanced.AdaptiveCacheManagement);
        Assert.True(advanced.DownloadInBackground);
    }

    [Fact]
    public void EveryPanelRoundTrips()
    {
        var storage = new PreferencesStorage(new MemoryPreferencesBackend());
        var prefs = new AppPreferences
        {
            General = new GeneralPreferences { DefaultEmailReader = "com.example.reader", ComposeFrom = ComposeFrom.Fixed },
            Appearance = new AppearancePreferences { Theme = AppTheme.Dark, TextSize = new TextSize(5) },
            List = new ListPreferences
            {
                RightEdgeSwipe = SwipeKind.Trash,
                Favorites = [FavoriteMailbox.Inbox, FavoriteMailbox.Label(new AccountId("a"), "Label_1")],
            },
            Reading = new ReadingPreferences { MarkRead = MarkReadPolicy.AfterDelay },
            Writing = new WritingPreferences { UndoSend = UndoSendDelay.Seconds30 },
            Notifications = new NotificationPreferences { Schedule = new NotificationSchedule { Enabled = true } },
            Ai = new AIPreferences { Model = "some-model" },
            Shortcuts = new ShortcutPreferences { Set = ShortcutSet.Gmail },
            Advanced = new AdvancedPreferences { VerboseLogging = true },
        };
        var changes = storage.SaveApp(prefs, new AppPreferences());
        Assert.Equal(9, changes.Select(change => change.Panel).Distinct().Count());
        Assert.Equal(prefs, storage.LoadApp());
        Assert.Empty(storage.SaveApp(prefs, prefs));

        var account = new AccountPreferences { Description = "Work", Notify = NotifyScope.Important, ReplySignatureId = "sig-1" };
        storage.Save(account, new AccountId("acc"));
        Assert.Equal(account, storage.Account(new AccountId("acc")));
        Assert.Equal(new AccountPreferences(), storage.Account(new AccountId("other")));
        storage.ForgetAccount(new AccountId("acc"));
        Assert.Equal(new AccountPreferences(), storage.Account(new AccountId("acc")));
    }

    [Fact]
    public void CorruptedJsonGivesTheDefaultsAndLeavesTheOtherPanelsAlone()
    {
        var backend = new MemoryPreferencesBackend();
        var storage = new PreferencesStorage(backend);
        storage.SaveApp(new AppPreferences { Appearance = new AppearancePreferences { Theme = AppTheme.Light } }, new AppPreferences());
        backend.Write(Key("general"), "{not json");
        backend.Write(Key("list"), "\"a string, not an object\"");
        var loaded = storage.LoadApp();
        Assert.Equal(new GeneralPreferences(), loaded.General);
        Assert.Equal(new ListPreferences(), loaded.List);
        Assert.Equal(AppTheme.Light, loaded.Appearance.Theme);
    }

    [Fact]
    public void MissingFieldsAndOldKeysTakeTheDefaultAndUnknownKeysAreIgnored()
    {
        var backend = new MemoryPreferencesBackend();
        backend.Write(Key("appearance"), """{"theme":"dark","removedInThisVersion":42}""");
        var loaded = new PreferencesStorage(backend).LoadApp();
        Assert.Equal(AppTheme.Dark, loaded.Appearance.Theme);
        Assert.Equal(ListDensity.Standard, loaded.Appearance.ListDensity);
        Assert.True(loaded.Appearance.UseDarkBackgroundsForMessages);
    }

    [Fact]
    public void AFieldWithAnUnknownOrWrongValueFallsBackAloneAndTheRestSurvives()
    {
        var backend = new MemoryPreferencesBackend();
        backend.Write(Key("appearance"), """{"theme":"neon","textSize":99,"listDensity":"compact","useDarkBackgroundsForMessages":"yes"}""");
        var loaded = new PreferencesStorage(backend).LoadApp().Appearance;
        Assert.Equal(AppTheme.System, loaded.Theme);
        Assert.Equal(8, loaded.TextSize.Step);
        Assert.Equal(ListDensity.Compact, loaded.ListDensity);
        Assert.True(loaded.UseDarkBackgroundsForMessages);
    }

    [Fact]
    public void ANestedObjectWithABadFieldFallsBackAsAWholeButItsSiblingsSurvive()
    {
        var backend = new MemoryPreferencesBackend();
        backend.Write(Key("notifications"), """{"enabled":false,"schedule":{"enabled":true,"startMinute":"nine"}}""");
        var loaded = new PreferencesStorage(backend).LoadApp().Notifications;
        Assert.False(loaded.Enabled);
        Assert.Equal(new NotificationSchedule(), loaded.Schedule);
    }

    [Fact]
    public void TheTextSizeIsClampedAndThePreviewLinesToo()
    {
        Assert.True(new TextSize(-3).Step == 0 && new TextSize(40).Step == 8);
        Assert.Equal(3, new ListPreferences { PreviewLines = 9 }.ClampedPreviewLines);
        Assert.Equal(0, new ListPreferences { PreviewLines = -1 }.ClampedPreviewLines);
    }

    [Fact]
    public void AccountPreferencesWithBadDataFallBack()
    {
        var backend = new MemoryPreferencesBackend();
        backend.Write(PreferencesStorage.Key(new AccountId("a")), """{"notify":"sometimes","description":"Home"}""");
        var loaded = new PreferencesStorage(backend).Account(new AccountId("a"));
        Assert.Equal(NotifyScope.Inbox, loaded.Notify);
        Assert.Equal("Home", loaded.Description);
    }

    [Fact]
    public void TheStoredNamesAreTheMacOnes()
    {
        var backend = new MemoryPreferencesBackend();
        new PreferencesStorage(backend).SaveApp(
            new AppPreferences
            {
                General = new GeneralPreferences { CodeHudPosition = CodeHUDPosition.TopRight, DeleteKey = DeleteKeyAction.ArchiveRemovingFromInbox },
                Writing = new WritingPreferences { UndoSend = UndoSendDelay.Seconds10 },
                Ai = new AIPreferences { Provider = AIProvider.OpenAICompatible, CompatibleBaseUrl = "http://localhost:11434/v1", Effort = AIEffortChoice.Xhigh },
            },
            old: null);
        Assert.Equal("gn.pref.panel.general", Key("general"));
        var general = backend.Read(Key("general"))!;
        Assert.Contains("\"codeHUDPosition\":\"topRight\"", general, StringComparison.Ordinal);
        Assert.Contains("\"deleteKey\":\"archiveRemovingFromInbox\"", general, StringComparison.Ordinal);
        Assert.Contains("\"loginCodeDisplay\":\"hud\"", general, StringComparison.Ordinal);
        Assert.Contains("\"undoSend\":10", backend.Read(Key("writing"))!, StringComparison.Ordinal);
        var ai = backend.Read(Key("ai"))!;
        Assert.Contains("\"provider\":\"openAICompatible\"", ai, StringComparison.Ordinal);
        Assert.Contains("\"compatibleBaseURL\"", ai, StringComparison.Ordinal);
        Assert.Contains("\"effort\":\"xhigh\"", ai, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUndoSendDelayThatIsNotOneOfTheFiveFallsBack()
    {
        var backend = new MemoryPreferencesBackend();
        backend.Write(Key("writing"), """{"undoSend":7,"format":"plainText"}""");
        var loaded = new PreferencesStorage(backend).LoadApp().Writing;
        Assert.Equal(UndoSendDelay.Seconds5, loaded.UndoSend);
        Assert.Equal(ComposeFormat.PlainText, loaded.Format);
    }
}

public class PreferencesStoreTests
{
    [Fact]
    public void EditsAreSavedPublishedAndReloaded()
    {
        var backend = new MemoryPreferencesBackend();
        var store = new PreferencesStore(backend);
        var seen = new List<PreferenceChange>();
        store.Changed += seen.Add;
        var a = new AccountId("a");
        store.Update(p => p with { Writing = p.Writing with { UndoSend = UndoSendDelay.Seconds20 } });
        store.Update(p => p with { Notifications = p.Notifications with { Sound = NotificationSound.None } });
        store.Update(p => p with { Notifications = p.Notifications with { Enabled = false } });
        store.SetAccount(a, p => p with { Notify = NotifyScope.None });
        store.SetAccount(a, p => p with { Notify = NotifyScope.None });
        Assert.Equal(
            [new PreferenceChange(PreferencePanel.Writing), new PreferenceChange(PreferencePanel.Notifications), new PreferenceChange(PreferencePanel.Notifications), PreferenceChange.ForAccount(a)],
            seen);

        var reloaded = new PreferencesStore(backend);
        Assert.Equal(UndoSendDelay.Seconds20, reloaded.App.Writing.UndoSend);
        Assert.False(reloaded.App.Notifications.Enabled);
        Assert.Equal(NotifyScope.None, reloaded.Account(a).Notify);
        reloaded.ForgetAccount(a);
        Assert.Equal(NotifyScope.Inbox, reloaded.Account(a).Notify);
    }

    [Fact]
    public void SettingTheSameValueDoesNotPublish()
    {
        var store = new PreferencesStore(new MemoryPreferencesBackend());
        var seen = new List<PreferenceChange>();
        store.Changed += seen.Add;
        store.Update(p => p with { Appearance = p.Appearance with { Theme = AppTheme.System } });
        store.Update(p => p with { General = p.General with { ShowDockBadge = false } });
        Assert.Equal([new PreferenceChange(PreferencePanel.General)], seen);
    }

    [Fact]
    public async Task TheAsyncStreamSeesTheChangesFromNowOn()
    {
        var store = new PreferencesStore(new MemoryPreferencesBackend());
        store.Update(p => p with { Advanced = p.Advanced with { VerboseLogging = true } });
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var seen = new List<PreferenceChange>();
        var reader = Task.Run(
            async () =>
            {
                await foreach (var change in store.Changes(cancel.Token))
                {
                    seen.Add(change);
                    if (seen.Count == 2)
                    {
                        break;
                    }
                }
            },
            cancel.Token);
        while (!cancel.IsCancellationRequested && seen.Count < 2)
        {
            store.Update(p => p with { Appearance = p.Appearance with { KeepSidebarDark = !p.Appearance.KeepSidebarDark } });
            await Task.Delay(20, cancel.Token);
        }

        await reader;
        Assert.All(seen, change => Assert.Equal(PreferencePanel.Appearance, change.Panel));
    }

    [Fact]
    public void NewPreferenceFieldsRoundTripAndDefault()
    {
        var backend = new MemoryPreferencesBackend();
        var store = new PreferencesStore(backend);
        Assert.True(!store.App.Appearance.KeepSidebarDark && store.App.Reading.ShowTrackerCount && store.App.Reading.ShowSenderLogos);
        Assert.True(!store.App.General.HideDockIcon && !store.App.General.ClearClipboardAfterCode);
        store.Update(p => p with
        {
            Appearance = p.Appearance with { KeepSidebarDark = true },
            Reading = p.Reading with { ShowSenderLogos = false },
            General = p.General with { HideDockIcon = true },
        });
        var again = new PreferencesStore(backend);
        Assert.True(again.App.Appearance.KeepSidebarDark && !again.App.Reading.ShowSenderLogos && again.App.General.HideDockIcon);

        // A panel stored before these fields existed still loads with their defaults.
        backend.Write(PreferencesStorage.Prefix + "panel.appearance", """{"theme":"dark"}""");
        var old = new PreferencesStore(backend).App.Appearance;
        Assert.True(old.Theme == AppTheme.Dark && !old.KeepSidebarDark);
    }
}

public class JsonFilePreferencesBackendTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "copera-mail-prefs-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_folder, "preferences.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ValuesSurviveAReopenAndStayReadableJson()
    {
        var store = new PreferencesStore(new JsonFilePreferencesBackend(FilePath));
        store.Update(p => p with { Appearance = p.Appearance with { Theme = AppTheme.Dark, TextSize = new TextSize(4) } });
        store.SetAccount(new AccountId("acc"), p => p with { Description = "Work" });

        var text = File.ReadAllText(FilePath);
        Assert.Contains("\"gn.pref.panel.appearance\"", text, StringComparison.Ordinal);
        Assert.Contains("\"theme\": \"dark\"", text, StringComparison.Ordinal);
        Assert.False(File.Exists(FilePath + ".tmp"));

        var again = new PreferencesStore(new JsonFilePreferencesBackend(FilePath));
        Assert.Equal(AppTheme.Dark, again.App.Appearance.Theme);
        Assert.Equal(4, again.App.Appearance.TextSize.Step);
        Assert.Equal("Work", again.Account(new AccountId("acc")).Description);
    }

    [Fact]
    public void AnUnreadableFileIsMovedAsideAndTheDefaultsApply()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, "{ this is not json");
        var store = new PreferencesStore(new JsonFilePreferencesBackend(FilePath));
        Assert.Equal(new AppPreferences(), store.App);
        Assert.True(File.Exists(FilePath + ".bad"));
        store.Update(p => p with { Advanced = p.Advanced with { VerboseLogging = true } });
        Assert.True(new PreferencesStore(new JsonFilePreferencesBackend(FilePath)).App.Advanced.VerboseLogging);
    }

    [Fact]
    public void RemovingAKeyRemovesItFromTheFile()
    {
        var backend = new JsonFilePreferencesBackend(FilePath);
        backend.Write("gn.pref.x", """{"a":1}""");
        Assert.Equal("""{"a":1}""", backend.Read("gn.pref.x"));
        backend.Remove("gn.pref.x");
        Assert.Null(new JsonFilePreferencesBackend(FilePath).Read("gn.pref.x"));
    }
}
