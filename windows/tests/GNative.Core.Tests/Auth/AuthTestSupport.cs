using System.Text;
using GNative.Core.Auth;
using GNative.Core.Tests.Gmail;

namespace GNative.Core.Tests.Auth;

internal static class AuthTestSupport
{
    public const string Account = "ana@example.test";

    public static readonly OAuthClient OAuthTestClient = new(
        "client-id.example.test",
        "client-secret-value",
        new Uri("http://127.0.0.1:1/auth"),
        new Uri("https://oauth.example.test/token"),
        new Uri("https://oauth.example.test/revoke"));

    /// <summary>A JWT with an unsigned payload, enough for <see cref="IdTokenClaims"/>.</summary>
    public static string MakeIdToken(string email, DateTimeOffset expiresAt)
    {
        var header = Pkce.Base64UrlEncode("{\"alg\":\"none\"}"u8);
        var payload = $"{{\"email\":\"{email}\",\"sub\":\"s1\",\"aud\":\"client\",\"email_verified\":true,\"exp\":{expiresAt.ToUnixTimeSeconds()}}}";
        return header + "." + Pkce.Base64UrlEncode(Encoding.UTF8.GetBytes(payload)) + ".sig";
    }

    public static string TokenJson(string access = "access-1", string? refresh = null, string? idToken = null, string? scope = null, int expiresIn = 3_600)
    {
        List<string> fields = [$"\"access_token\":\"{access}\"", $"\"expires_in\":{expiresIn}", "\"token_type\":\"Bearer\""];
        if (refresh is not null)
        {
            fields.Add($"\"refresh_token\":\"{refresh}\"");
        }

        if (idToken is not null)
        {
            fields.Add($"\"id_token\":\"{idToken}\"");
        }

        if (scope is not null)
        {
            fields.Add($"\"scope\":\"{scope}\"");
        }

        return "{" + string.Join(',', fields) + "}";
    }

    public static Dictionary<string, string> FormFields(RecordedRequest request) => ParsePairs(request.BodyText);

    public static Dictionary<string, string> ParsePairs(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2)
            {
                result[parts[0]] = Uri.UnescapeDataString(parts[1]);
            }
        }

        return result;
    }

    public static Dictionary<string, string> Query(Uri url) => ParsePairs(url.Query.TrimStart('?'));

    /// <summary>The status of a GET to a loopback URL, or null when nothing answers (the port is closed).</summary>
    public static async Task<int?> Fetch(string url)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            using var response = await http.GetAsync(new Uri(url));
            return (int)response.StatusCode;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }
}

/// <summary>A manually advanced wall clock.</summary>
internal sealed class FakeNow
{
    private readonly object _gate = new();
    private DateTimeOffset _value = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    public DateTimeOffset Date
    {
        get
        {
            lock (_gate)
            {
                return _value;
            }
        }
    }

    public void Advance(double seconds)
    {
        lock (_gate)
        {
            _value = _value.AddSeconds(seconds);
        }
    }
}
