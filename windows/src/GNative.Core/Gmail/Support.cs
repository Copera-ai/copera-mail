using System.Globalization;
using System.Text;

namespace GNative.Core.Gmail;

/// <summary>Supplies OAuth access tokens to the Gmail client. The per-account authenticator of <c>GNative.Core.Auth</c> implements it.</summary>
public interface IAccessTokenProvider
{
    /// <summary>A valid access token, refreshing it when needed.</summary>
    Task<string> GetAccessTokenAsync(CancellationToken cancellationToken);

    /// <summary>Drops the cached access token (the server answered 401), so the next call renews it.</summary>
    void InvalidateAccessToken();
}

/// <summary>Exceptions thrown by an <see cref="IAccessTokenProvider"/> can say whether trying again later may help.</summary>
public interface ITransientFailure
{
    bool IsTransient { get; }
}

/// <summary>Time source of the quota governor and of the retry backoff; tests replace it so nothing really sleeps. Seconds, as doubles.</summary>
public sealed class GmailClock
{
    public GmailClock(Func<double> now, Func<double, CancellationToken, Task> sleep)
    {
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(sleep);
        Now = now;
        Sleep = sleep;
    }

    public Func<double> Now { get; }

    public Func<double, CancellationToken, Task> Sleep { get; }

    /// <summary>The real clock: a monotonic stopwatch and <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</summary>
    public static GmailClock System { get; } = new(
        () => global::System.Diagnostics.Stopwatch.GetTimestamp() / (double)global::System.Diagnostics.Stopwatch.Frequency,
        (seconds, token) => seconds > 0 ? Task.Delay(TimeSpan.FromSeconds(seconds), token) : Task.CompletedTask);
}

internal static class Base64Url
{
    public static string Encode(ReadOnlySpan<byte> data) =>
        Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static byte[]? Decode(string text)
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

internal static class UrlEncoding
{
    /// <summary>Percent-encodes everything but the RFC 3986 unreserved characters (so <c>+</c>, <c>/</c> and <c>&amp;</c> are escaped).</summary>
    public static string Component(string text) => Uri.EscapeDataString(text);

    public static string Query(IEnumerable<KeyValuePair<string, string?>> items)
    {
        var builder = new StringBuilder();
        foreach (var (name, value) in items)
        {
            if (builder.Length > 0)
            {
                builder.Append('&');
            }

            builder.Append(Component(name));
            if (value is not null)
            {
                builder.Append('=').Append(Component(value));
            }
        }

        return builder.ToString();
    }

    /// <summary>Parses a header value as seconds (Swift <c>TimeInterval(String)</c>); an HTTP date or garbage gives null.</summary>
    public static double? Seconds(string? text) =>
        text is not null && double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
}
