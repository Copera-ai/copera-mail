using System.Text.Json;
using System.Text.Json.Serialization;

namespace GNative.Core.Auth;

/// <summary>
/// The Desktop OAuth client. Read at run time from the environment or <c>%USERPROFILE%\.config\gnative\oauth-client.json</c>; never from git.
/// <see cref="ToString"/> never shows the secret.
/// </summary>
public sealed record OAuthClient
{
    public const string IdVariable = "GNATIVE_OAUTH_CLIENT_ID";
    public const string SecretVariable = "GNATIVE_OAUTH_CLIENT_SECRET";

    public static Uri DefaultAuthUrl { get; } = new("https://accounts.google.com/o/oauth2/v2/auth");

    public static Uri DefaultTokenUrl { get; } = new("https://oauth2.googleapis.com/token");

    public static Uri DefaultRevokeUrl { get; } = new("https://oauth2.googleapis.com/revoke");

    public OAuthClient(string clientId, string? clientSecret = null, Uri? authUrl = null, Uri? tokenUrl = null, Uri? revokeUrl = null)
    {
        ClientId = clientId;
        ClientSecret = clientSecret;
        AuthUrl = authUrl ?? DefaultAuthUrl;
        TokenUrl = tokenUrl ?? DefaultTokenUrl;
        RevokeUrl = revokeUrl ?? DefaultRevokeUrl;
    }

    public string ClientId { get; init; }

    /// <summary>Treated as a secret even though Google calls it that only for compatibility with installed apps.</summary>
    public string? ClientSecret { get; init; }

    public Uri AuthUrl { get; init; }

    public Uri TokenUrl { get; init; }

    public Uri RevokeUrl { get; init; }

    public static string DefaultFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".config",
        "gnative",
        "oauth-client.json");

    public override string ToString() => $"OAuthClient(clientID: {ClientId}, clientSecret: {(ClientSecret is null ? "nil" : "<redacted>")})";

    /// <summary>
    /// Environment variables win; otherwise the JSON file (Google's "Desktop app" download).
    /// <paramref name="embedded"/> is the release-build fallback filled by the build step that reads the local file.
    /// </summary>
    /// <param name="environment">The variables to read; null reads the process environment.</param>
    public static OAuthClient Load(IReadOnlyDictionary<string, string>? environment = null, string? filePath = null, OAuthClient? embedded = null)
    {
        string? Variable(string name) => environment is null
            ? Environment.GetEnvironmentVariable(name)
            : environment.GetValueOrDefault(name);

        var path = filePath ?? DefaultFilePath;
        if (Variable(IdVariable) is { } id && !string.IsNullOrWhiteSpace(id))
        {
            var secret = Variable(SecretVariable);
            return new OAuthClient(id, string.IsNullOrEmpty(secret) ? null : secret);
        }

        byte[]? data = null;
        try
        {
            data = File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Missing or unreadable: fall through to the embedded client, like the Swift loader.
        }

        if (data is not null)
        {
            return Parse(data);
        }

        return embedded
            ?? throw AuthException.ClientNotConfigured(
                $"set {IdVariable} or create {path} with the Desktop OAuth client JSON");
    }

    /// <summary>
    /// Whether the client file is private to its owner. On Unix-like systems that is mode 0600; on Windows files under the user's profile
    /// carry the profile's per-user ACL, so an existing file counts as private.
    /// </summary>
    public static bool HasStrictPermissions(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        var mode = File.GetUnixFileMode(filePath);
        return (mode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) == 0;
    }

    public static OAuthClient Parse(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        ClientFile? file;
        try
        {
            file = JsonSerializer.Deserialize<ClientFile>(data);
        }
        catch (JsonException)
        {
            throw AuthException.ClientInvalid("unreadable JSON");
        }

        if (file is null)
        {
            throw AuthException.ClientInvalid("unreadable JSON");
        }

        if (file.Installed is not { } section)
        {
            throw AuthException.ClientInvalid(
                file.Web is null
                    ? "missing the 'installed' key (Desktop app client)"
                    : "it is a Web application client; create a Desktop app client");
        }

        if (string.IsNullOrWhiteSpace(section.ClientId))
        {
            throw AuthException.ClientInvalid("empty client_id");
        }

        var tokenUrl = Endpoint(section.TokenUri, DefaultTokenUrl, "token_uri");
        return new OAuthClient(
            section.ClientId,
            string.IsNullOrEmpty(section.ClientSecret) ? null : section.ClientSecret,
            Endpoint(section.AuthUri, DefaultAuthUrl, "auth_uri"),
            tokenUrl,
            RevokeUrlNextTo(tokenUrl));
    }

    /// <summary>The revoke endpoint sits next to the token one (<c>.../token</c> becomes <c>.../revoke</c>).</summary>
    internal static Uri RevokeUrlNextTo(Uri tokenUrl)
    {
        if (!tokenUrl.AbsolutePath.EndsWith("token", StringComparison.Ordinal))
        {
            return DefaultRevokeUrl;
        }

        var builder = new UriBuilder(tokenUrl) { Path = tokenUrl.AbsolutePath[..^"token".Length] + "revoke", Query = string.Empty };
        return builder.Uri;
    }

    /// <summary>Accepts https, and http only on loopback (fake servers of the tests).</summary>
    private static Uri Endpoint(string? text, Uri fallback, string name)
    {
        if (text is null)
        {
            return fallback;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var url))
        {
            throw AuthException.InsecureUrl(name);
        }

        var loopback = url.Host is "127.0.0.1" or "localhost" or "[::1]" or "::1";
        if (url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && loopback))
        {
            return url;
        }

        throw AuthException.InsecureUrl(name);
    }

    private sealed class ClientFile
    {
        [JsonPropertyName("installed")]
        public ClientSection? Installed { get; set; }

        [JsonPropertyName("web")]
        public ClientSection? Web { get; set; }
    }

    private sealed class ClientSection
    {
        [JsonPropertyName("client_id")]
        public string ClientId { get; set; } = string.Empty;

        [JsonPropertyName("client_secret")]
        public string? ClientSecret { get; set; }

        [JsonPropertyName("auth_uri")]
        public string? AuthUri { get; set; }

        [JsonPropertyName("token_uri")]
        public string? TokenUri { get; set; }
    }
}

/// <summary>OAuth scopes (contracts in docs/plans/swift-migration.md section 3).</summary>
public static class GoogleScope
{
    public const string OpenId = "openid";
    public const string Email = "email";
    public const string GmailModify = "https://www.googleapis.com/auth/gmail.modify";
    public const string GmailSettingsBasic = "https://www.googleapis.com/auth/gmail.settings.basic";
    public const string ContactsReadonly = "https://www.googleapis.com/auth/contacts.readonly";

    /// <summary>Needed by <c>otherContacts.list</c>.</summary>
    public const string ContactsOtherReadonly = "https://www.googleapis.com/auth/contacts.other.readonly";

    public static IReadOnlyList<string> Standard { get; } = [OpenId, Email, GmailModify, GmailSettingsBasic, ContactsReadonly, ContactsOtherReadonly];
}
