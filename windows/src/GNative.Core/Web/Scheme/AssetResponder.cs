using System.Text;

namespace GNative.Core.Web;

/// <summary>
/// Serves the app's own files (<c>x-gn://app/r/&lt;name&gt;</c>): the composer page and its scripts and styles, for instance. The
/// files come from a lookup the host provides (embedded resources or the install folder); this class only does the mapping
/// from URL to file name and MIME type and adds the same security headers as every other response. Names are one path
/// segment: nothing with a separator or a leading dot is ever looked up.
/// </summary>
public static class AssetResponder
{
    /// <summary>Content type by extension (<c>null</c> for a type the app does not serve).</summary>
    public static string? MimeType(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var dot = name.LastIndexOf('.');
        if (dot < 0)
        {
            return null;
        }

        return name[(dot + 1)..].ToLowerInvariant() switch
        {
            "html" or "htm" => "text/html; charset=utf-8",
            "js" or "mjs" => "text/javascript; charset=utf-8",
            "css" => "text/css; charset=utf-8",
            "json" => "application/json; charset=utf-8",
            "svg" => "image/svg+xml",
            "png" => "image/png",
            "jpg" or "jpeg" => "image/jpeg",
            "gif" => "image/gif",
            "webp" => "image/webp",
            "woff2" => "font/woff2",
            "woff" => "font/woff",
            "txt" => "text/plain; charset=utf-8",
            _ => null,
        };
    }

    /// <summary>A name that is a single, plain file name.</summary>
    public static bool IsSafeName(string name) =>
        name.Length > 0 && name[0] != '.' && !name.Contains('/', StringComparison.Ordinal) && !name.Contains('\\', StringComparison.Ordinal)
        && !name.Contains(':', StringComparison.Ordinal) && !name.Any(char.IsControl);

    /// <summary>The response for <paramref name="url"/>, or 404 when it is not an asset URL or the lookup has no such file.</summary>
    /// <param name="lookup">Returns the bytes of the asset with this (decoded) name, or <c>null</c> (a <c>byte[]</c>, so no empty buffer can be mistaken for "no asset").</param>
    /// <param name="csp">The CSP of the page (a document gets the composer's own policy; scripts and styles share it).</param>
    public static MessageResponse Respond(string url, Func<string, byte[]?> lookup, string csp)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(lookup);
        ArgumentNullException.ThrowIfNull(csp);
        if (GNScheme.Parse(url) is not AssetRoute route)
        {
            return MessageResponder.NotFound();
        }

        var name = WebText.PercentDecode(route.Name);
        if (name is null || !IsSafeName(name) || MimeType(name) is not { } mime || lookup(name) is not { } data)
        {
            return MessageResponder.NotFound();
        }

        return new MessageResponse(200, MessageResponder.Headers(mime, csp), data);
    }

    /// <summary>Convenience for tests and simple hosts: the asset body as UTF-8 text.</summary>
    public static string Text(MessageResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return Encoding.UTF8.GetString(response.Body.Span);
    }
}
