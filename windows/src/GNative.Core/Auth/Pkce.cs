using System.Security.Cryptography;
using System.Text;

namespace GNative.Core.Auth;

/// <summary>PKCE (RFC 7636) pair with the S256 method.</summary>
public sealed record Pkce
{
    public Pkce(string verifier)
    {
        Verifier = verifier;
        Challenge = ChallengeFor(verifier);
    }

    public string Verifier { get; }

    public string Challenge { get; }

    /// <summary>32 random bytes: a 43-character verifier.</summary>
    public static Pkce Generate() => new(RandomToken(32));

    public static string ChallengeFor(string verifier)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        return Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));
    }

    /// <summary>Unpredictable URL-safe text (also used for the OAuth <c>state</c>).</summary>
    public static string RandomToken(int bytes) => Base64UrlEncode(RandomNumberGenerator.GetBytes(bytes));

    internal static string Base64UrlEncode(ReadOnlySpan<byte> data) =>
        Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    internal static byte[]? Base64UrlDecode(string text)
    {
        var base64 = text.Replace('-', '+').Replace('_', '/');
        while (base64.Length % 4 != 0)
        {
            base64 += "=";
        }

        try
        {
            return Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
