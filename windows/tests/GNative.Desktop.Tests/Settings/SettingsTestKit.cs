using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Mail;
using GNative.Desktop.Settings;

namespace GNative.Desktop.Tests.Settings;

/// <summary>A Settings model over memory and fixtures, with the fictitious accounts of the design.</summary>
internal sealed class SettingsHarness
{
    public static readonly AccountId Personal = new("fixture-personal");
    public static readonly AccountId Nodo = new("fixture-nodo");
    public static readonly AccountId Atelier = new("fixture-atelier");

    public SettingsHarness(bool seededLibrary = true)
    {
        Backend = new MemoryPreferencesBackend();
        Preferences = new PreferencesStore(Backend);
        Colors = new AccountColorStore(Backend, new Random(7));
        Library = new FixtureSettingsLibrary(seededLibrary);
        Admin = new FixtureAccountAdmin();
        Ai = new FixtureAiSettings();
        System = new FixtureSystemSettings();
        Accounts =
        [
            new RailAccount(Personal, "Personal", "lia@personal.example"),
            new RailAccount(Nodo, "Nodo", "lia@nodo.example"),
            new RailAccount(Atelier, "Atelier", "lia@atelier.example", Connection: AccountConnection.SignInExpired),
        ];
        Model = new SettingsModel(Preferences, Colors, new SettingsServices(Library, Admin, Ai, System), () => Accounts);
    }

    public MemoryPreferencesBackend Backend { get; }

    public PreferencesStore Preferences { get; }

    public AccountColorStore Colors { get; }

    public FixtureSettingsLibrary Library { get; }

    public FixtureAccountAdmin Admin { get; }

    public FixtureAiSettings Ai { get; }

    public FixtureSystemSettings System { get; }

    public List<RailAccount> Accounts { get; }

    public SettingsModel Model { get; }
}
