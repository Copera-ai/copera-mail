using System.Net;

namespace GNative.Core.Avatar;

/// <summary>What a download returned.</summary>
/// <param name="Body">The response body, within the size limit.</param>
/// <param name="ContentType">The <c>Content-Type</c> header, when present. Never trusted to decide the image type.</param>
/// <param name="FinalUrl">The URL after redirects (to resolve relative <c>href</c>s).</param>
public sealed record Fetched(ReadOnlyMemory<byte> Body, string? ContentType, Uri FinalUrl);

/// <summary>Why a download failed (never carries the URL or the body).</summary>
public enum FetchError
{
    Insecure,
    HostNotAllowed,
    TooLarge,
    Status,
    Network,
    Timeout,
    Redirect,
}

/// <summary>A failed download.</summary>
public sealed class FetchException : Exception
{
    public FetchException(FetchError error)
        : base("Avatar download failed: " + error)
    {
        Error = error;
    }

    public FetchException()
        : this(FetchError.Network)
    {
    }

    public FetchException(string message)
        : base(message)
    {
        Error = FetchError.Network;
    }

    public FetchException(string message, Exception innerException)
        : base(message, innerException)
    {
        Error = FetchError.Network;
    }

    public FetchError Error { get; }
}

/// <summary>How far a request (and its redirects) may go.</summary>
public readonly record struct FetchScope
{
    private FetchScope(string? org)
    {
        Org = org;
    }

    /// <summary>The organizational domain a request is limited to; null for any https host.</summary>
    public string? Org { get; }

    /// <summary>Any https host (a People API contact photo; a logo pointed to by the sender's own DNS).</summary>
    public static FetchScope AnyHttps => default;

    /// <summary>Only the given organizational domain and its subdomains (the sender's domain icon).</summary>
    public static FetchScope SameOrg(string org) => new(org);

    internal bool Allows(string host) => Org is null || AvatarDomain.Within(host, Org);
}

/// <summary>Downloads a URL with a size limit.</summary>
public interface IAvatarFetching
{
    /// <exception cref="FetchException">The download was refused or failed.</exception>
    Task<Fetched> GetAsync(Uri url, int maxBytes, FetchScope scope, CancellationToken cancellationToken = default);
}

/// <summary>Public/private address checks.</summary>
public static class IPAddressCheck
{
    /// <summary>An IP literal in text form, or null when it is not one (a name, or a legacy short form such as <c>127.1</c>).</summary>
    internal static IPAddress? ParseLiteral(string text)
    {
        var bare = text.StartsWith('[') && text.EndsWith(']') ? text[1..^1] : text;
        if (bare.Contains(':', StringComparison.Ordinal))
        {
            return IPAddress.TryParse(bare, out var v6) && v6.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? v6 : null;
        }

        var parts = bare.Split('.');
        if (parts.Length != 4)
        {
            return null;
        }

        var octets = new byte[4];
        for (var i = 0; i < 4; i++)
        {
            if (!byte.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out octets[i]))
            {
                return null;
            }
        }

        return new IPAddress(octets);
    }

    /// <summary>A routable address on the public internet.</summary>
    public static bool IsPublicIPv4(ReadOnlySpan<byte> o)
    {
        if (o.Length != 4)
        {
            return false;
        }

        if (o[0] == 0 || o[0] == 10 || o[0] == 127 || o[0] >= 224)
        {
            return false;
        }

        return !(o[0] == 169 && o[1] == 254)
            && !(o[0] == 172 && o[1] is >= 16 and < 32)
            && !(o[0] == 192 && o[1] == 168)
            && !(o[0] == 100 && o[1] is >= 64 and < 128)
            && !(o[0] == 192 && o[1] == 0 && o[2] == 0)
            && !(o[0] == 198 && o[1] is 18 or 19);
    }

    public static bool IsPublicIPv6(ReadOnlySpan<byte> b)
    {
        if (b.Length != 16)
        {
            return false;
        }

        if (!b[..10].ContainsAnyExcept((byte)0) && b[10] == 0xFF && b[11] == 0xFF)
        {
            return IsPublicIPv4(b[12..16]);
        }

        if (!b.ContainsAnyExcept((byte)0) || (!b[..15].ContainsAnyExcept((byte)0) && b[15] == 1))
        {
            return false;
        }

        return b[0] != 0xFF
            && (b[0] & 0xFE) != 0xFC
            && !(b[0] == 0xFE && (b[1] & 0xC0) == 0x80)
            && !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8);
    }

    public static bool IsPublic(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? IsPublicIPv4(bytes) : IsPublicIPv6(bytes);
    }

    /// <summary>Public or private, from an IP literal in text form; null when it is not an IP.</summary>
    public static bool? IsPublicLiteral(string text) => ParseLiteral(text) is { } address ? IsPublic(address) : null;

    /// <summary>Resolves <paramref name="host"/>; true only if it has addresses and all of them are public.</summary>
    internal static async Task<bool> ResolvesOnlyToPublicAddressesAsync(
        string host, Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolve, CancellationToken cancellationToken)
    {
        try
        {
            var addresses = await resolve(host, cancellationToken).ConfigureAwait(false);
            return addresses.Count > 0 && addresses.All(IsPublic);
        }
        catch (System.Net.Sockets.SocketException)
        {
            return false;
        }
    }

    internal static async Task<IReadOnlyList<IPAddress>> SystemResolveAsync(string host, CancellationToken cancellationToken) =>
        await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
}

/// <summary>The type of an image from its first bytes, with the extension of the cached file. Does not trust <c>Content-Type</c>.</summary>
internal static class ImageSniffer
{
    private static ReadOnlySpan<byte> PngMagic => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static ReadOnlySpan<byte> JpegMagic => [0xFF, 0xD8, 0xFF];

    private static ReadOnlySpan<byte> IcoMagic => [0, 0, 1, 0];

    internal static string? ExtensionFor(ReadOnlySpan<byte> data)
    {
        var head = data[..Math.Min(12, data.Length)];
        if (head.StartsWith(PngMagic))
        {
            return "png";
        }

        if (head.StartsWith(JpegMagic))
        {
            return "jpg";
        }

        if (head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8))
        {
            return "gif";
        }

        if (data.Length > 12 && head.StartsWith("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8))
        {
            return "webp";
        }

        return head.StartsWith(IcoMagic) && data.Length > 6 ? "ico" : null;
    }
}
