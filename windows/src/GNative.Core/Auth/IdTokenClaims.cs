using System.Text.Json;
using System.Text.Json.Serialization;

namespace GNative.Core.Auth;

/// <summary>
/// Claims of a Google ID token. The signature is not checked: the token came straight from Google's token endpoint over TLS,
/// and the push relay verifies it again.
/// </summary>
public sealed record IdTokenClaims
{
    private IdTokenClaims()
    {
    }

    public string? Email { get; private init; }

    public bool? EmailVerified { get; private init; }

    public string? Subject { get; private init; }

    public string? Audience { get; private init; }

    public DateTimeOffset? ExpiresAt { get; private init; }

    public static IdTokenClaims Parse(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        var pieces = token.Split('.');
        if (pieces.Length != 3 || Pkce.Base64UrlDecode(pieces[1]) is not { } data)
        {
            throw AuthException.IdTokenProblem("malformed");
        }

        Payload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<Payload>(data);
        }
        catch (JsonException)
        {
            throw AuthException.IdTokenProblem("malformed");
        }

        if (payload is null)
        {
            throw AuthException.IdTokenProblem("malformed");
        }

        return new IdTokenClaims
        {
            Email = payload.Email,
            EmailVerified = payload.EmailVerified,
            Subject = payload.Sub,
            Audience = payload.Aud,
            ExpiresAt = payload.Exp is { } exp ? DateTimeOffset.FromUnixTimeMilliseconds((long)(exp * 1_000)) : null,
        };
    }

    private sealed class Payload
    {
        [JsonPropertyName("email")]
        public string? Email { get; set; }

        [JsonPropertyName("email_verified")]
        public bool? EmailVerified { get; set; }

        [JsonPropertyName("sub")]
        public string? Sub { get; set; }

        [JsonPropertyName("aud")]
        public string? Aud { get; set; }

        [JsonPropertyName("exp")]
        public double? Exp { get; set; }
    }
}
