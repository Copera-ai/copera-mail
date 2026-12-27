import Foundation
@testable import GNCore
import Testing

private func freshDefaults() -> UserDefaults {
    let name = "gnative-prefs-tests-\(UUID().uuidString)"
    let defaults = UserDefaults(suiteName: name) ?? .standard
    defaults.removePersistentDomain(forName: name)
    return defaults
}

@Suite("Preferences: defaults and storage")
struct PreferencesStorageTests {
    @Test func theDefaultsMatchTheLegacyCaptures() {
        let prefs = AppPreferences()
        #expect(prefs.general.groupIntoConversations && prefs.general.playSoundEffects)
        #expect(prefs.general.defaultEmailReader == nil && prefs.general.composeFrom == .automatic)
        #expect(prefs.appearance.textSize.step == 1 && prefs.appearance.useDarkBackgroundsForMessages)
        #expect(prefs.appearance.theme == .system && prefs.appearance.listDensity == .standard)
        #expect(prefs.list.leftEdgeSwipe == .markUnread && prefs.list.secondaryLeftEdgeSwipe == .star)
        #expect(prefs.list.rightEdgeSwipe == .archive && prefs.list.secondaryRightEdgeSwipe == .trash)
        #expect(prefs.list.nextSelection == .rowBelow && prefs.list.favorites == FavoriteMailbox.factory)
        #expect(prefs.reading.conversationOrder == .oldestFirst && prefs.reading.preventTracking && !prefs.reading.preventRemoteImages)
        #expect(prefs.writing.undoSend == .seconds5 && prefs.writing.selectionQuoting == .askMe)
        #expect(prefs.notifications.enabled && prefs.notifications.bannerAction == .archive && !prefs.notifications.schedule.enabled)
        #expect(!prefs.ai.enabled && prefs.shortcuts.set == .gnative)
        #expect(prefs.advanced.adaptiveCacheManagement && !prefs.advanced.clientSideSnoozing)
        #expect(AccountPreferences().notify == .inbox)
    }

    @Test func theAdvancedPanelSavedBeforeBackgroundDownloadsKeepsItsValuesAndTurnsItOn() throws {
        let old = Data(#"{"verboseLogging":true,"clientSideSnoozing":true,"adaptiveCacheManagement":false}"#.utf8)
        let advanced = try JSONDecoder().decode(AdvancedPreferences.self, from: old)
        #expect(advanced.verboseLogging && advanced.clientSideSnoozing && !advanced.adaptiveCacheManagement)
        #expect(advanced.downloadInBackground)
    }

    @Test func loginCodesDefaultToTheNotchAndMigrateFromTheOldSwitch() throws {
        #expect(GeneralPreferences().loginCodeDisplay == .notch)
        let decode = { (json: String) throws -> GeneralPreferences in try JSONDecoder().decode(GeneralPreferences.self, from: Data(json.utf8)) }
        #expect(try decode(#"{"showLoginCodeHUD":false}"#).loginCodeDisplay == .notification)
        #expect(try decode(#"{"showLoginCodeHUD":true}"#).loginCodeDisplay == .notch)
        #expect(try decode("{}").loginCodeDisplay == .notch)
        // The new key wins over the old one, and an unknown value falls back alone.
        #expect(try decode(#"{"showLoginCodeHUD":false,"loginCodeDisplay":"hud"}"#).loginCodeDisplay == .hud)
        #expect(try decode(#"{"loginCodeDisplay":"island","hideDockIcon":true}"#).hideDockIcon)
        #expect(try decode(#"{"loginCodeDisplay":"island"}"#).loginCodeDisplay == .notch)
        // Saved again, only the new key is written.
        var migrated = try decode(#"{"showLoginCodeHUD":false}"#)
        migrated.codeHUDOffset = 60
        let text = try String(bytes: JSONEncoder().encode(migrated), encoding: .utf8) ?? ""
        #expect(text.contains("loginCodeDisplay") && !text.contains("showLoginCodeHUD"))
        #expect(try decode(text) == migrated)
    }

    @Test func everyPanelRoundTrips() {
        let storage = PreferencesStorage(defaults: freshDefaults())
        var prefs = AppPreferences()
        prefs.general.defaultEmailReader = "com.example.reader"
        prefs.general.composeFrom = .fixed
        prefs.appearance.theme = .dark
        prefs.appearance.textSize = TextSize(5)
        prefs.list.rightEdgeSwipe = .trash
        prefs.list.favorites = [.inbox, .label(account: AccountID("a"), id: "Label_1")]
        prefs.reading.markRead = .afterDelay
        prefs.writing.undoSend = .seconds30
        prefs.notifications.schedule.enabled = true
        prefs.ai.model = "some-model"
        prefs.shortcuts.set = .gmail
        prefs.advanced.verboseLogging = true
        let changes = storage.saveApp(prefs, replacing: AppPreferences())
        #expect(Set(changes.map { "\($0)" }).count == 9)
        #expect(storage.loadApp() == prefs)
        #expect(storage.saveApp(prefs, replacing: prefs).isEmpty)

        var account = AccountPreferences()
        account.description = "Work"
        account.notify = .important
        account.replySignatureID = "sig-1"
        storage.save(account, for: AccountID("acc"))
        #expect(storage.account(AccountID("acc")) == account)
        #expect(storage.account(AccountID("other")) == AccountPreferences())
        storage.forgetAccount(AccountID("acc"))
        #expect(storage.account(AccountID("acc")) == AccountPreferences())
    }

    @Test func corruptedJSONGivesTheDefaultsAndLeavesTheOtherPanelsAlone() {
        let defaults = freshDefaults()
        let storage = PreferencesStorage(defaults: defaults)
        var prefs = AppPreferences()
        prefs.appearance.theme = .light
        storage.saveApp(prefs, replacing: AppPreferences())
        defaults.set(Data("{not json".utf8), forKey: PreferencesStorage.key("general"))
        defaults.set("a string, not data", forKey: PreferencesStorage.key("list"))
        let loaded = storage.loadApp()
        #expect(loaded.general == GeneralPreferences())
        #expect(loaded.list == ListPreferences())
        #expect(loaded.appearance.theme == .light)
    }

    @Test func missingFieldsAndOldKeysTakeTheDefaultAndUnknownKeysAreIgnored() {
        let defaults = freshDefaults()
        defaults.set(Data(#"{"theme":"dark","removedInThisVersion":42}"#.utf8), forKey: PreferencesStorage.key("appearance"))
        let loaded = PreferencesStorage(defaults: defaults).loadApp()
        #expect(loaded.appearance.theme == .dark)
        #expect(loaded.appearance.listDensity == .standard)
        #expect(loaded.appearance.useDarkBackgroundsForMessages)
    }

    @Test func aFieldWithAnUnknownOrWrongValueFallsBackAloneAndTheRestSurvives() {
        let defaults = freshDefaults()
        let json = #"{"theme":"neon","textSize":99,"listDensity":"compact","useDarkBackgroundsForMessages":"yes"}"#
        defaults.set(Data(json.utf8), forKey: PreferencesStorage.key("appearance"))
        let loaded = PreferencesStorage(defaults: defaults).loadApp().appearance
        #expect(loaded.theme == .system)
        #expect(loaded.textSize.step == 8)
        #expect(loaded.listDensity == .compact)
        #expect(loaded.useDarkBackgroundsForMessages)
    }

    @Test func theTextSizeIsClampedAndThePreviewLinesToo() {
        #expect(TextSize(-3).step == 0 && TextSize(40).step == 8)
        var list = ListPreferences()
        list.previewLines = 9
        #expect(list.clampedPreviewLines == 3)
        list.previewLines = -1
        #expect(list.clampedPreviewLines == 0)
    }

    @Test func accountPreferencesWithBadDataFallBack() {
        let defaults = freshDefaults()
        defaults.set(Data(#"{"notify":"sometimes","description":"Home"}"#.utf8), forKey: PreferencesStorage.key(account: AccountID("a")))
        let loaded = PreferencesStorage(defaults: defaults).account(AccountID("a"))
        #expect(loaded.notify == .inbox)
        #expect(loaded.description == "Home")
    }
}

@Suite("Preferences: observable store") @MainActor
struct PreferencesStoreTests {
    @Test func editsAreSavedPublishedAndReloaded() async {
        let defaults = freshDefaults()
        let store = PreferencesStore(defaults: defaults)
        let changes = store.changes()
        store.app.writing.undoSend = .seconds20
        store.app.notifications.sound = .none
        store.app.notifications.enabled = false
        store.setAccount(AccountID("a")) { $0.notify = .none }
        store.setAccount(AccountID("a")) { $0.notify = .none }
        var seen: [PreferenceChange] = []
        for await change in changes {
            seen.append(change)
            if seen.count == 4 { break }
        }
        #expect(seen == [.writing, .notifications, .notifications, .account(AccountID("a"))])

        let reloaded = PreferencesStore(defaults: defaults)
        #expect(reloaded.app.writing.undoSend == .seconds20)
        #expect(!reloaded.app.notifications.enabled)
        #expect(reloaded.account(AccountID("a")).notify == NotifyScope.none)
        reloaded.forgetAccount(AccountID("a"))
        #expect(reloaded.account(AccountID("a")).notify == .inbox)
    }

    @Test func settingTheSameValueDoesNotPublish() async {
        let store = PreferencesStore(defaults: freshDefaults())
        let changes = store.changes()
        store.app.appearance.theme = .system
        store.app.general.showDockBadge = false
        for await change in changes {
            #expect(change == .general)
            break
        }
    }
}

@Suite("Preferences: shortcuts")
struct ShortcutTests {
    @Test(arguments: ShortcutSet.allCases)
    func noTwoBindingsShareAKeyInASet(set: ShortcutSet) {
        let bindings = ShortcutTable.bindings(for: set)
        var seen = Set<ShortcutBinding.Key>()
        for binding in bindings {
            #expect(seen.insert(ShortcutBinding.Key(stroke: binding.stroke, then: binding.then)).inserted, "\(set) repeats \(binding.stroke)")
        }
        // A key that starts a chord cannot also be a command by itself.
        for prefix in ShortcutTable.chordPrefixes(in: set) {
            #expect(!bindings.contains { $0.stroke == prefix && $0.then == nil })
        }
    }

    @Test func markReadIsABannerActionAndUnknownValuesFallBackToArchive() throws {
        #expect(BannerAction.allCases == [.archive, .trash, .markRead])
        #expect(BannerAction.markRead.rawValue == "markRead" && BannerAction.markRead.title == "Mark as Read")
        #expect(BannerAction.markRead.symbol == "envelope.open" && BannerAction.markRead.confirmation == "Marked as read")
        let chosen = try JSONDecoder().decode(NotificationPreferences.self, from: Data(#"{"bannerAction":"markRead","sound":"none"}"#.utf8))
        #expect(chosen.bannerAction == .markRead && chosen.sound == .none)
        let unknown = TolerantCoding.decode(default: NotificationPreferences(), from: Data(#"{"bannerAction":"snooze","sound":"none"}"#.utf8))
        #expect(unknown.bannerAction == .archive && unknown.sound == .none)
    }

    @Test func settingsSavedBeforeDeliveryExistedKeepWorkingAndDefaultToTheSystem() throws {
        let old = Data(
            #"{"enabled":false,"bannerAction":"trash","sound":"none","schedule":{"enabled":true,"startMinute":540,"endMinute":1080,"weekdays":[2]}}"#.utf8
        )
        let direct = try JSONDecoder().decode(NotificationPreferences.self, from: old)
        let tolerant = TolerantCoding.decode(default: NotificationPreferences(), from: old)
        for decoded in [direct, tolerant] {
            #expect(decoded.delivery == .system && decoded.enabled == false && decoded.sound == .none && decoded.bannerAction == .trash)
        }
        let account = TolerantCoding.decode(default: AccountPreferences(), from: Data(#"{"notify":"all","sound":"none"}"#.utf8))
        #expect(account.delivery == nil && account.notify == .all && account.sound == .none)
        // A value a newer build wrote that this one does not know falls back to the default alone.
        let unknown = TolerantCoding.decode(default: NotificationPreferences(), from: Data(#"{"enabled":false,"delivery":"banner"}"#.utf8))
        #expect(unknown.delivery == .system && unknown.enabled == false)
    }

    @Test func displayDurationsDefaultTolerantlyAndRoundTrip() throws {
        #expect(NotificationPreferences().notchMailDuration == .seconds10 && GeneralPreferences().codeDisplayDuration == .seconds12)
        // Settings saved before the durations existed, or with a value this build does not know, fall back to the default alone.
        let old = TolerantCoding.decode(default: NotificationPreferences(), from: Data(#"{"enabled":false}"#.utf8))
        #expect(old.notchMailDuration == .seconds10 && old.enabled == false)
        let unknown = TolerantCoding.decode(default: NotificationPreferences(), from: Data(#"{"notchMailDuration":7,"enabled":false}"#.utf8))
        #expect(unknown.notchMailDuration == .seconds10 && unknown.enabled == false)
        let general = try JSONDecoder().decode(GeneralPreferences.self, from: Data(#"{"codeDisplayDuration":99,"hideDockIcon":true}"#.utf8))
        #expect(general.codeDisplayDuration == .seconds12 && general.hideDockIcon)
        var changed = NotificationPreferences()
        changed.notchMailDuration = .untilDismissed
        let again = TolerantCoding.decode(default: NotificationPreferences(), from: TolerantCoding.encode(changed))
        #expect(again.notchMailDuration == .untilDismissed && again.notchMailDuration.seconds == nil)
        #expect(DisplayDuration.seconds30.seconds == 30 && DisplayDuration.untilDismissed.settingsTitle == "Until dismissed")
    }

    @Test func deliveryRoundTripsGloballyAndPerAccount() throws {
        var global = NotificationPreferences()
        global.delivery = .notchAndSystem
        #expect(TolerantCoding.decode(default: NotificationPreferences(), from: TolerantCoding.encode(global)).delivery == .notchAndSystem)
        var account = AccountPreferences()
        #expect(TolerantCoding.decode(default: AccountPreferences(), from: TolerantCoding.encode(account)).delivery == nil)
        account.delivery = NotificationDelivery.none
        #expect(TolerantCoding.decode(default: AccountPreferences(), from: TolerantCoding.encode(account)).delivery == NotificationDelivery.none)
        #expect(NotificationDelivery.allCases.map(\.settingsTitle) == [
            "Notch only", "Notch and Notification Center", "Notification Center only", "None",
        ])
    }

    @Test func everySetHasTheAccountKeys() {
        for set in ShortcutSet.allCases {
            for number in 1...9 {
                #expect(ShortcutTable.command(for: KeyStroke(String(number), .control), in: set) == .switchAccount(number))
            }
            #expect(ShortcutTable.command(for: KeyStroke("0", .control), in: set) == .showAllAccounts)
        }
    }

    @Test func theGmailSetHasTheLegacyKeysAndGnativeHasNoSingleKeys() {
        let gmail: [(String, ShortcutCommand)] = [
            ("c", .newMessage), ("r", .reply), ("a", .replyAll), ("f", .forward), ("e", .archive), ("#", .trash),
            ("j", .nextConversation), ("k", .previousConversation), ("s", .star), ("u", .markUnread), ("/", .messageSearch),
        ]
        for (key, command) in gmail { #expect(ShortcutTable.command(for: KeyStroke(key), in: .gmail) == command) }
        #expect(ShortcutTable.command(for: KeyStroke("g"), then: "i", in: .gmail) == .goInbox)
        #expect(ShortcutTable.command(for: KeyStroke("R"), in: .gmail) == nil)
        #expect(!ShortcutTable.bindings(for: .gnative).contains { $0.isSingleKey })
        #expect(!ShortcutTable.bindings(for: .appleMail).contains { $0.isSingleKey })
    }
}
