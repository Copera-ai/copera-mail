using System.Text.Json;
using System.Text.Json.Serialization;

namespace GNative.Core.Auth;

/// <summary>Account key: the e-mail without surrounding spaces, in lower case.</summary>
public static class AccountKey
{
    public static string Normalize(string email)
    {
        ArgumentNullException.ThrowIfNull(email);
        return email.Trim().ToLowerInvariant();
    }
}

/// <summary>What is persisted per account: the refresh token and granted scopes, as <c>{refresh_token, scopes, version:1}</c>.</summary>
public sealed record StoredCredential(string RefreshToken, IReadOnlyList<string> Scopes)
{
    public const int FormatVersion = 1;

    public bool Equals(StoredCredential? other) =>
        other is not null && RefreshToken == other.RefreshToken && Scopes.SequenceEqual(other.Scopes);

    public override int GetHashCode() => HashCode.Combine(RefreshToken, Scopes.Count);

    /// <summary>Never shows the token.</summary>
    public override string ToString() => $"StoredCredential(refreshToken: <redacted>, scopes: [{string.Join(", ", Scopes)}])";

    /// <summary>The JSON stored, keys in alphabetical order: <c>{"refresh_token":...,"scopes":[...],"version":1}</c>.</summary>
    public byte[] Encode()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("refresh_token", RefreshToken);
            writer.WriteStartArray("scopes");
            foreach (var scope in Scopes)
            {
                writer.WriteStringValue(scope);
            }

            writer.WriteEndArray();
            writer.WriteNumber("version", FormatVersion);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    public static StoredCredential Decode(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Wire? wire;
        try
        {
            wire = JsonSerializer.Deserialize<Wire>(data);
        }
        catch (JsonException)
        {
            throw StoreException.Corrupt();
        }

        if (wire is null || wire.Version != FormatVersion || string.IsNullOrEmpty(wire.RefreshToken))
        {
            throw StoreException.Corrupt();
        }

        return new StoredCredential(wire.RefreshToken, wire.Scopes ?? []);
    }

    private sealed class Wire
    {
        [JsonPropertyName("version")]
        public int Version { get; set; }

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; set; }

        [JsonPropertyName("scopes")]
        public List<string>? Scopes { get; set; }
    }
}

/// <summary>Where the credential of each account is kept. Calls are synchronous and may block briefly (file and DPAPI access).</summary>
public interface ITokenStore
{
    void Save(string account, StoredCredential credential);

    StoredCredential? Load(string account);

    /// <summary>Does not fail when the account has no entry.</summary>
    void Delete(string account);
}

/// <summary>Keeps everything in memory (tests and previews). Stores the encoded JSON, so the wire format is exercised too.</summary>
public sealed class InMemoryTokenStore : ITokenStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, byte[]> _items = [];

    public void Save(string account, StoredCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        var data = credential.Encode();
        lock (_gate)
        {
            _items[AccountKey.Normalize(account)] = data;
        }
    }

    public StoredCredential? Load(string account)
    {
        byte[]? data;
        lock (_gate)
        {
            _items.TryGetValue(AccountKey.Normalize(account), out data);
        }

        return data is null ? null : StoredCredential.Decode(data);
    }

    public void Delete(string account)
    {
        lock (_gate)
        {
            _items.Remove(AccountKey.Normalize(account));
        }
    }

    /// <summary>The raw JSON held for an account (tests check the format).</summary>
    public byte[]? RawValue(string account)
    {
        lock (_gate)
        {
            return _items.GetValueOrDefault(AccountKey.Normalize(account));
        }
    }
}
