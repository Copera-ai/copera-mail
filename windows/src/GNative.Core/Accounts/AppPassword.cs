using System.Text;
using System.Text.Json;

namespace GNative.Core.Accounts;

/// <summary>Why reading or writing an app password failed.</summary>
public enum AppPasswordErrorKind
{
    /// <summary>The stored item is not a valid <c>{version: 2, kind: "appPassword", password}</c> document, or cannot be decrypted.</summary>
    Corrupt,

    /// <summary>The password is empty once its spaces are removed.</summary>
    EmptyPassword,

    /// <summary>The file could not be read or written.</summary>
    Storage,
}

/// <summary>A typed failure of an app password store. The message never carries the password.</summary>
public sealed class AppPasswordException : Exception
{
    public AppPasswordException(AppPasswordErrorKind kind, Exception? inner = null)
        : base("app password: " + kind, inner)
    {
        Kind = kind;
    }

    public AppPasswordErrorKind Kind { get; }
}

/// <summary>Where the app password of each account is kept (DPAPI files in the app). Calls are synchronous and may block briefly.</summary>
public interface IAppPasswordStore
{
    /// <summary>Stores the password (spaces removed) for the e-mail, replacing any previous one.</summary>
    void Save(string email, string password);

    /// <summary>The password, or <c>null</c> when the account has none.</summary>
    string? Load(string email);

    /// <summary>Does not fail when the account has no entry.</summary>
    void Delete(string email);
}

/// <summary>The wire format and the normalization rules shared by every store (the Mac stores the same document in the Keychain).</summary>
public static class AppPasswordCredential
{
    public const int FormatVersion = 2;

    public const string Kind = "appPassword";

    /// <summary>Account key: the e-mail without surrounding spaces, in lower case.</summary>
    public static string NormalizedEmail(string email)
    {
        ArgumentNullException.ThrowIfNull(email);
        return email.Trim().ToLowerInvariant();
    }

    /// <summary>Keeps only Unicode letters and decimal digits (case preserved). Google shows app passwords in groups (<c>abcd efgh ijkl mnop</c>) and a copy can carry invisible characters (zero-width space, BOM, bidi marks, soft hyphen): whitespace, control, format and punctuation characters are all dropped.</summary>
    public static string NormalizedPassword(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        return string.Concat(password.Where(char.IsLetterOrDigit));
    }

    /// <summary>The JSON document (keys in sorted order), UTF-8.</summary>
    public static byte[] Encode(string password)
    {
        var normalized = NormalizedPassword(password);
        if (normalized.Length == 0)
        {
            throw new AppPasswordException(AppPasswordErrorKind.EmptyPassword);
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("kind", Kind);
            writer.WriteString("password", normalized);
            writer.WriteNumber("version", FormatVersion);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>The password of a stored document.</summary>
    public static string Decode(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        try
        {
            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var number) && number == FormatVersion
                && root.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String && kind.GetString() == Kind
                && root.TryGetProperty("password", out var password) && password.ValueKind == JsonValueKind.String
                && password.GetString() is { Length: > 0 } value)
            {
                return value;
            }
        }
        catch (JsonException)
        {
            // Not a document: corrupt, as below.
        }

        throw new AppPasswordException(AppPasswordErrorKind.Corrupt);
    }
}

/// <summary>Keeps everything in memory (tests). Stores the encoded JSON, so the wire format is exercised too.</summary>
public sealed class InMemoryAppPasswordStore : IAppPasswordStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]> _items = [];

    public void Save(string email, string password)
    {
        var data = AppPasswordCredential.Encode(password);
        lock (_gate)
        {
            _items[AppPasswordCredential.NormalizedEmail(email)] = data;
        }
    }

    public string? Load(string email)
    {
        byte[]? data;
        lock (_gate)
        {
            _items.TryGetValue(AppPasswordCredential.NormalizedEmail(email), out data);
        }

        return data is null ? null : AppPasswordCredential.Decode(data);
    }

    public void Delete(string email)
    {
        lock (_gate)
        {
            _items.Remove(AppPasswordCredential.NormalizedEmail(email));
        }
    }

    /// <summary>The raw JSON held for an account (tests check the format).</summary>
    public byte[]? RawValue(string email)
    {
        lock (_gate)
        {
            return _items.GetValueOrDefault(AppPasswordCredential.NormalizedEmail(email));
        }
    }

    /// <summary>Replaces what is stored for an account with arbitrary bytes (tests of the corrupt case).</summary>
    public void SetRaw(string email, byte[] data)
    {
        lock (_gate)
        {
            _items[AppPasswordCredential.NormalizedEmail(email)] = data;
        }
    }
}

/// <summary>What the user types in the "Add Gmail account" fields, cleaned up.</summary>
public static class AppPasswordInput
{
    private const int PasswordLength = 16;

    /// <summary>Google shows the 16 letters in groups of four with spaces; the login wants them without.</summary>
    public static string Normalized(string password) => AppPasswordCredential.NormalizedPassword(password);

    /// <summary>A password is ready to try once it has 16 letters or digits after normalization.</summary>
    public static bool IsComplete(string password) => Normalized(password).Length == PasswordLength;

    public static string NormalizedEmail(string email) => AppPasswordCredential.NormalizedEmail(email);

    /// <summary>A plausible address: one @, a dot in the domain, no spaces.</summary>
    public static bool IsPlausibleEmail(string email)
    {
        var value = NormalizedEmail(email);
        var parts = value.Split('@');
        if (parts.Length != 2 || parts[0].Length == 0 || value.Contains(' ', StringComparison.Ordinal))
        {
            return false;
        }

        var domain = parts[1];
        return domain.Contains('.', StringComparison.Ordinal) && !domain.StartsWith('.') && !domain.EndsWith('.');
    }

    /// <summary>Google Workspace (a custom domain) as opposed to a personal Gmail address.</summary>
    public static bool IsWorkspace(string email)
    {
        if (!IsPlausibleEmail(email))
        {
            return false;
        }

        var domain = NormalizedEmail(email).Split('@')[^1];
        return domain is not ("gmail.com" or "googlemail.com");
    }

    /// <summary>The name shown for a new account: the part before the @ with its first letter in upper case.</summary>
    public static string DisplayName(string email)
    {
        var normalized = NormalizedEmail(email);
        var local = normalized.Split('@')[0];
        return local.Length == 0 ? normalized : char.ToUpperInvariant(local[0]) + local[1..];
    }
}
