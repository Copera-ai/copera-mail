using System.Threading.Channels;
using GNative.Core.Mail;

namespace GNative.Core.Preferences;

public enum PreferencePanel
{
    General,
    Appearance,
    List,
    Reading,
    Writing,
    Notifications,
    Ai,
    Shortcuts,
    Advanced,
    Account,
}

/// <summary>What changed, for the domain to react to (undo send in the sync, notifications in the app services).</summary>
public readonly record struct PreferenceChange(PreferencePanel Panel, AccountId Account = default)
{
    public static PreferenceChange ForAccount(AccountId account) => new(PreferencePanel.Account, account);
}

/// <summary>
/// Reads and writes the preferences under <c>gn.pref.*</c>. Safe from any thread: domain code that is not on the UI thread (the app
/// services) uses this directly; Settings uses <see cref="PreferencesStore"/>.
/// </summary>
public sealed class PreferencesStorage
{
    public const string Prefix = "gn.pref.";

    private readonly IPreferencesBackend _backend;

    public PreferencesStorage(IPreferencesBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        _backend = backend;
    }

    public static string Key(string panel) => Prefix + "panel." + panel;

    public static string Key(AccountId account) => Prefix + "account." + account.Value;

    public AppPreferences LoadApp()
    {
        var all = new AppPreferences();
        return all with
        {
            General = Read("general", all.General),
            Appearance = Read("appearance", all.Appearance),
            List = Read("list", all.List),
            Reading = Read("reading", all.Reading),
            Writing = Read("writing", all.Writing),
            Notifications = Read("notifications", all.Notifications),
            Ai = Read("ai", all.Ai),
            Shortcuts = Read("shortcuts", all.Shortcuts),
            Advanced = Read("advanced", all.Advanced),
        };
    }

    /// <summary>Just the reading panel: the message window and the web layer read this one on their own.</summary>
    public ReadingPreferences LoadReading() => Read("reading", new ReadingPreferences());

    /// <summary>Writes only the panels that differ from <paramref name="old"/> and returns which ones.</summary>
    public IReadOnlyList<PreferenceChange> SaveApp(AppPreferences value, AppPreferences? old)
    {
        ArgumentNullException.ThrowIfNull(value);
        var changes = new List<PreferenceChange>();

        void Put<T>(Func<AppPreferences, T> panel, string name, PreferencePanel change)
            where T : class
        {
            if (old is not null && EqualityComparer<T>.Default.Equals(panel(old), panel(value)))
            {
                return;
            }

            _backend.Write(Key(name), TolerantCoding.Encode(panel(value)));
            changes.Add(new PreferenceChange(change));
        }

        Put(p => p.General, "general", PreferencePanel.General);
        Put(p => p.Appearance, "appearance", PreferencePanel.Appearance);
        Put(p => p.List, "list", PreferencePanel.List);
        Put(p => p.Reading, "reading", PreferencePanel.Reading);
        Put(p => p.Writing, "writing", PreferencePanel.Writing);
        Put(p => p.Notifications, "notifications", PreferencePanel.Notifications);
        Put(p => p.Ai, "ai", PreferencePanel.Ai);
        Put(p => p.Shortcuts, "shortcuts", PreferencePanel.Shortcuts);
        Put(p => p.Advanced, "advanced", PreferencePanel.Advanced);
        return changes;
    }

    public AccountPreferences Account(AccountId id) => TolerantCoding.Decode(new AccountPreferences(), _backend.Read(Key(id)));

    public void Save(AccountPreferences preferences, AccountId id) => _backend.Write(Key(id), TolerantCoding.Encode(preferences));

    public void ForgetAccount(AccountId id) => _backend.Remove(Key(id));

    private T Read<T>(string panel, T fallback)
        where T : class => TolerantCoding.Decode(fallback, _backend.Read(Key(panel)));
}

/// <summary>
/// The model Settings edits. <see cref="Update"/> and <see cref="SetAccount"/> save what changed and tell <see cref="Changed"/>
/// (on the calling thread, after the lock is released). <see cref="Changes"/> is the same as an async stream.
/// </summary>
public sealed class PreferencesStore
{
    private readonly PreferencesStorage _storage;
    private readonly object _gate = new();
    private readonly Dictionary<AccountId, AccountPreferences> _accounts = [];
    private readonly Dictionary<Guid, Channel<PreferenceChange>> _streams = [];
    private AppPreferences _app;

    public PreferencesStore(IPreferencesBackend backend)
    {
        _storage = new PreferencesStorage(backend);
        _app = _storage.LoadApp();
    }

    /// <summary>Raised after a preference was saved, once per panel that changed.</summary>
    public event Action<PreferenceChange>? Changed;

    public AppPreferences App
    {
        get
        {
            lock (_gate)
            {
                return _app;
            }
        }
    }

    /// <summary>Applies an edit to the app preferences; saves and announces only the panels that differ.</summary>
    public void Update(Func<AppPreferences, AppPreferences> edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        IReadOnlyList<PreferenceChange> changes;
        lock (_gate)
        {
            var old = _app;
            _app = edit(old);
            changes = _storage.SaveApp(_app, old);
        }

        foreach (var change in changes)
        {
            Publish(change);
        }
    }

    public AccountPreferences Account(AccountId id)
    {
        lock (_gate)
        {
            if (_accounts.TryGetValue(id, out var value))
            {
                return value;
            }

            value = _storage.Account(id);
            _accounts[id] = value;
            return value;
        }
    }

    public void SetAccount(AccountId id, Func<AccountPreferences, AccountPreferences> edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        lock (_gate)
        {
            var before = Account(id);
            var value = edit(before);
            if (value == before)
            {
                return;
            }

            _accounts[id] = value;
            _storage.Save(value, id);
        }

        Publish(PreferenceChange.ForAccount(id));
    }

    /// <summary>Drops an account's preferences (the account was removed).</summary>
    public void ForgetAccount(AccountId id)
    {
        lock (_gate)
        {
            _accounts.Remove(id);
            _storage.ForgetAccount(id);
        }

        Publish(PreferenceChange.ForAccount(id));
    }

    /// <summary>Every change from now on. Each call gets its own stream; it ends when <paramref name="cancellation"/> does.</summary>
    public async IAsyncEnumerable<PreferenceChange> Changes([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellation = default)
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateUnbounded<PreferenceChange>();
        lock (_gate)
        {
            _streams[id] = channel;
        }

        try
        {
            await foreach (var change in channel.Reader.ReadAllAsync(cancellation))
            {
                yield return change;
            }
        }
        finally
        {
            lock (_gate)
            {
                _streams.Remove(id);
            }
        }
    }

    private void Publish(PreferenceChange change)
    {
        Channel<PreferenceChange>[] streams;
        lock (_gate)
        {
            streams = [.. _streams.Values];
        }

        foreach (var stream in streams)
        {
            stream.Writer.TryWrite(change);
        }

        Changed?.Invoke(change);
    }
}
