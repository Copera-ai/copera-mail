using System.Text;
using System.Text.RegularExpressions;

namespace GNative.Core.AI;

/// <summary>An API key: descriptions and reflection show <c>&lt;redacted&gt;</c>.</summary>
public sealed class ApiKey : IEquatable<ApiKey>
{
    private readonly string _value;

    public ApiKey(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    /// <summary>The key in clear: only to build the header or to store it.</summary>
    public string Expose() => _value;

    public bool Equals(ApiKey? other) => other is not null && string.Equals(_value, other._value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as ApiKey);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_value);

    public override string ToString() => "<redacted>";

    public static bool operator ==(ApiKey? left, ApiKey? right) => Equals(left, right);

    public static bool operator !=(ApiKey? left, ApiKey? right) => !Equals(left, right);
}

/// <summary>Where API keys live. The real one is a DPAPI-protected file store; tests and previews use <see cref="InMemoryApiKeyStore"/>.</summary>
public interface IApiKeyStore
{
    /// <summary>The key of the provider (<c>anthropic</c>, <c>openai</c>, <c>openai-compatible</c>); null if none is stored.</summary>
    ApiKey? Load(string providerId);

    /// <summary>Stores (or replaces) the key.</summary>
    void Save(ApiKey key, string providerId);

    /// <summary>Deletes the key; no error if it did not exist.</summary>
    void Delete(string providerId);
}

/// <summary>A store in memory, for tests and previews.</summary>
public sealed class InMemoryApiKeyStore : IApiKeyStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ApiKey> _keys = [];

    public ApiKey? Load(string providerId)
    {
        lock (_gate)
        {
            return _keys.GetValueOrDefault(providerId);
        }
    }

    public void Save(ApiKey key, string providerId)
    {
        lock (_gate)
        {
            _keys[providerId] = key;
        }
    }

    public void Delete(string providerId)
    {
        lock (_gate)
        {
            _keys.Remove(providerId);
        }
    }
}

/// <summary>
/// Protects bytes for the current user. The Windows implementation (DPAPI, <c>ProtectedData</c> with CurrentUser scope) lives in
/// GNative.Desktop, which can use Windows APIs; the Core only needs this seam.
/// </summary>
public interface IBlobProtector
{
    byte[] Protect(byte[] plain);

    /// <summary>Implementations throw <see cref="System.Security.Cryptography.CryptographicException"/> when the blob cannot be opened.</summary>
    byte[] Unprotect(byte[] protectedBytes);
}

/// <summary>
/// One protected file per provider (<c>&lt;directory&gt;\&lt;providerId&gt;.bin</c>), for example in
/// <c>%LOCALAPPDATA%\Copera Mail Data\ai-keys</c>. The Windows counterpart of the Keychain store: keys are never written in plain text.
/// </summary>
public sealed partial class ProtectedFileApiKeyStore : IApiKeyStore
{
    private readonly string _directory;
    private readonly IBlobProtector _protector;

    public ProtectedFileApiKeyStore(string directory, IBlobProtector protector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(protector);
        _directory = directory;
        _protector = protector;
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex ProviderIdPattern();

    private string PathFor(string providerId)
    {
        // The id becomes a file name: only the known shape is accepted, so it can never point outside the directory.
        if (providerId is null || !ProviderIdPattern().IsMatch(providerId) || providerId.StartsWith('.'))
        {
            throw new AIException(AIError.NotConfigured("provider id"));
        }

        return Path.Combine(_directory, providerId + ".bin");
    }

    public ApiKey? Load(string providerId)
    {
        var path = PathFor(providerId);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var plain = _protector.Unprotect(File.ReadAllBytes(path));
            return new ApiKey(new UTF8Encoding(false, true).GetString(plain));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            throw new AIException(AIError.Storage(error.GetType().Name));
        }
        catch (DecoderFallbackException)
        {
            throw new AIException(AIError.BadOutput);
        }
    }

    public void Save(ApiKey key, string providerId)
    {
        ArgumentNullException.ThrowIfNull(key);
        var path = PathFor(providerId);
        try
        {
            Directory.CreateDirectory(_directory);
            var blob = _protector.Protect(Encoding.UTF8.GetBytes(key.Expose()));
            // Write next to the target and move over it, so a crash never leaves half a key behind.
            var temporary = path + ".tmp";
            File.WriteAllBytes(temporary, blob);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            throw new AIException(AIError.Storage(error.GetType().Name));
        }
    }

    public void Delete(string providerId)
    {
        var path = PathFor(providerId);
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new AIException(AIError.Storage(error.GetType().Name));
        }
    }
}
