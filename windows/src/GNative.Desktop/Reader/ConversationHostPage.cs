using System.Security.Cryptography;
using GNative.Core.Web;

namespace GNative.Desktop.Reader;

/// <summary>The conversation page: a small shell, our style and our script (with its nonce). Message HTML never goes in it.</summary>
public static class ConversationHostPage
{
    /// <summary>A fresh random nonce for one load of the page.</summary>
    public static string NewNonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    public static string Html(string nonce, string? contrastScript = MessageContrastScript.Source)
    {
        ArgumentNullException.ThrowIfNull(nonce);
        // The nonce and the contrast body are the only dynamic parts; the nonce is hex, the script is ours (it comes from the HTML layer).
        var script = ConversationHostScript.Js.Replace("/*CONTRAST*/", contrastScript ?? string.Empty, StringComparison.Ordinal);
        return $"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><title>Conversation</title>
            <style>{ConversationHostStyles.Css}</style></head>
            <body><div id="app"></div>
            <script nonce="{nonce}">{script}</script>
            </body></html>
            """;
    }
}
