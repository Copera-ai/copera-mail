using System.Text.Json;
using System.Text.Json.Nodes;
using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Design;

namespace GNative.Desktop.Settings;

/// <summary>
/// Account colour per account id, persisted under <c>gn.pref.account-colors</c> as <c>{ accountId: "#DARK|#LIGHT" }</c>. A missing key
/// means "not assigned" (ported from AccountColorStore.swift).
/// </summary>
public sealed class AccountColorStore
{
    public const string StorageKey = "gn.pref.account-colors";

    private readonly IPreferencesBackend _backend;
    private readonly Random _random;
    private readonly Dictionary<AccountId, AccountTint> _colors = [];

    public AccountColorStore(IPreferencesBackend backend, Random? random = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        _backend = backend;
        _random = random ?? Random.Shared;
        Load();
    }

    /// <summary>Raised after a colour was set or removed.</summary>
    public event EventHandler? Changed;

    public IReadOnlyDictionary<AccountId, AccountTint> Colors => _colors;

    public AccountTint? Tint(AccountId account) => _colors.TryGetValue(account, out var tint) ? tint : null;

    /// <summary>A default or blank id names no account: it never gets a colour (it would be an entry nothing can remove).</summary>
    private static bool IsAccount(AccountId account) => !string.IsNullOrWhiteSpace(account.Value);

    public void SetTint(AccountTint tint, AccountId account)
    {
        ArgumentNullException.ThrowIfNull(tint);
        if (!IsAccount(account))
        {
            throw new ArgumentException("An account id is required.", nameof(account));
        }

        _colors[account] = tint;
        Persist();
    }

    /// <summary>Custom colour: stores the pair derived from <paramref name="hex"/>. Returns it, or null when the hex is invalid.</summary>
    public AccountTint? SetCustomColor(string hex, AccountId account)
    {
        if (!IsAccount(account) || CustomTint.Derive(hex) is not { } tint)
        {
            return null;
        }

        SetTint(tint, account);
        return tint;
    }

    public void RemoveTint(AccountId account)
    {
        if (IsAccount(account) && _colors.Remove(account))
        {
            Persist();
        }
    }

    /// <summary>Keeps only the colours of these accounts (the others were removed while the app was not running).</summary>
    public void Retain(IReadOnlyCollection<AccountId> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var gone = _colors.Keys.Where(key => !accounts.Contains(key)).ToList();
        foreach (var key in gone)
        {
            _ = _colors.Remove(key);
        }

        if (gone.Count > 0)
        {
            Persist();
        }
    }

    /// <summary>The colour of an account; a new account gets a random palette colour no other account uses.</summary>
    public AccountTint EnsureTint(AccountId account)
    {
        if (!IsAccount(account))
        {
            // Nothing is stored for it: the first palette colour keeps a stray lookup from failing.
            return AccountPalette.Entries[0].Tint;
        }

        if (_colors.TryGetValue(account, out var existing))
        {
            return existing;
        }

        var free = AccountPalette.Free(_colors.Where(pair => pair.Key != account).Select(pair => pair.Value));
        var pool = free.Count > 0 ? free : [.. AccountPalette.Entries.Select(entry => entry.Tint)];
        var tint = pool[_random.Next(pool.Count)];
        SetTint(tint, account);
        return tint;
    }

    private void Load()
    {
        if (_backend.Read(StorageKey) is not { } json)
        {
            return;
        }

        try
        {
            if (JsonNode.Parse(json) is not JsonObject stored)
            {
                return;
            }

            var poisoned = false;
            foreach (var (key, value) in stored)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    poisoned = true;
                    continue;
                }

                if (value is JsonValue text && text.TryGetValue<string>(out var pair) && Parse(pair) is { } tint)
                {
                    _colors[new AccountId(key)] = tint;
                }
            }

            if (poisoned)
            {
                Persist();
            }
        }
        catch (JsonException)
        {
            // Unreadable: every account gets a colour again.
        }
    }

    private static AccountTint? Parse(string pair)
    {
        var parts = pair.Split('|');
        return parts.Length == 2 && GnRgb.TryParse(parts[0], out var dark) && GnRgb.TryParse(parts[1], out var light)
            ? new AccountTint(dark.Hex, light.Hex)
            : null;
    }

    private void Persist()
    {
        var stored = new JsonObject();
        foreach (var (account, tint) in _colors)
        {
            stored[account.Value] = $"{tint.DarkHex}|{tint.LightHex}";
        }

        _backend.Write(StorageKey, stored.ToJsonString());
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
