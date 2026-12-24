using System.Runtime.InteropServices;

namespace GNative.Core.Web;

/// <summary>An inline part of a message (<c>cid:</c>) that the scheme handler serves.</summary>
public sealed record InlineResource(ReadOnlyMemory<byte> Data, string MimeType);

/// <summary>What the scheme handler answers for one URL.</summary>
public sealed record MessageResponse(int Status, IReadOnlyDictionary<string, string> Headers, ReadOnlyMemory<byte> Body)
{
    /// <summary>The body as a stream for the host (<c>CoreWebView2WebResourceResponse</c> takes one).</summary>
    public Stream OpenBody() =>
        MemoryMarshal.TryGetArray(Body, out var segment) && segment.Array is { } array
            ? new MemoryStream(array, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(Body.ToArray(), writable: false);
}

/// <summary>The content behind one message web view: the document, its inline parts and the remote-content mode.</summary>
public sealed record ServedMessage(
    int Generation, int Index, MessageDocument Document, IReadOnlyDictionary<string, InlineResource> Inline, RemoteContent Remote);

/// <summary>Pure answer logic of the <c>x-gn</c> scheme (the host only forwards to it).</summary>
public static class MessageResponder
{
    public static MessageResponse Respond(string url, ServedMessage? served)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (served is null || GNScheme.Parse(url) is not { } route)
        {
            return NotFound();
        }

        switch (route)
        {
            case MessageRoute message when message.Generation == served.Generation && message.Index == served.Index:
                {
                    var headers = Headers("text/html; charset=utf-8", ContentSecurity.MessageCsp(served.Remote));
                    return new MessageResponse(200, headers, System.Text.Encoding.UTF8.GetBytes(served.Document.Html));
                }

            case CidRoute cid when cid.Generation == served.Generation && cid.Index == served.Index:
                {
                    if (!served.Inline.TryGetValue(cid.ContentId, out var part))
                    {
                        return NotFound();
                    }

                    return new MessageResponse(200, Headers(part.MimeType, ContentSecurity.ResourceCsp), part.Data);
                }

            default:
                return NotFound();
        }
    }

    internal static Dictionary<string, string> Headers(string contentType, string csp)
    {
        var headers = new Dictionary<string, string>(ContentSecurity.CommonHeaders(), StringComparer.Ordinal)
        {
            ["Content-Type"] = contentType,
            ["Content-Security-Policy"] = csp,
        };
        return headers;
    }

    internal static MessageResponse NotFound() =>
        new(404, Headers("text/plain; charset=utf-8", ContentSecurity.ResourceCsp), ReadOnlyMemory<byte>.Empty);
}
