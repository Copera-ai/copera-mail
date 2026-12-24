using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GNative.Core.Push;

/// <summary>A message from the relay (protocol v1, <c>gnative-server/docs/protocol.md</c>). Unknown fields are ignored.</summary>
public abstract record PushMessage
{
    private PushMessage()
    {
    }

    public sealed record Ready(int ProtocolVersion) : PushMessage;

    public sealed record Changed(string HistoryId) : PushMessage;

    public sealed record TestOk : PushMessage;

    public sealed record ErrorFrame(string Code) : PushMessage;

    /// <summary>A well-formed message of a type this client does not know.</summary>
    public sealed record Unknown : PushMessage;
}

public static class PushCodec
{
    /// <summary>The protocol version this client speaks.</summary>
    public const int SupportedProtocol = 1;

    /// <summary>The only frame a client sends.</summary>
    public const string TestFrame = "{\"type\":\"test\"}";

    /// <summary><c>null</c> when the frame is not a JSON object with a text <c>type</c> (or a known field has the wrong type).</summary>
    public static PushMessage? Decode(string text)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var typeElement)
                || typeElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            // A present, non-null field of the wrong type makes the whole frame invalid (as in the Swift decoder).
            int? protocolVersion = null;
            if (root.TryGetProperty("protocol", out var protocolElement) && protocolElement.ValueKind != JsonValueKind.Null)
            {
                if (protocolElement.ValueKind != JsonValueKind.Number || !protocolElement.TryGetInt64(out var version))
                {
                    return null;
                }

                protocolVersion = (int)Math.Clamp(version, int.MinValue, int.MaxValue);
            }

            string? code = null;
            if (root.TryGetProperty("code", out var codeElement) && codeElement.ValueKind != JsonValueKind.Null)
            {
                if (codeElement.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                code = codeElement.GetString();
            }

            return typeElement.GetString() switch
            {
                "ready" => new PushMessage.Ready(protocolVersion ?? 0),
                "gmail.changed" => HistoryId(root) is { Length: > 0 } id ? new PushMessage.Changed(id) : new PushMessage.Unknown(),
                "test.ok" => new PushMessage.TestOk(),
                "error" => new PushMessage.ErrorFrame(code ?? string.Empty),
                _ => new PushMessage.Unknown(),
            };
        }
    }

    /// <summary>The relay sends the history id as decimal text; a bare number is accepted too.</summary>
    private static string? HistoryId(JsonElement root)
    {
        if (!root.TryGetProperty("historyId", out var element))
        {
            return null;
        }

        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number when element.TryGetUInt64(out var number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => null,
        };
    }
}

public static class PushAccount
{
    /// <summary><c>hex(sha256(utf8(lowercase(email))))</c>: the relay's account name. 64 lower-case hexadecimal characters.</summary>
    public static string Hash(string email) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(email.ToLowerInvariant())));
}

public sealed record PushEndpoint
{
    public static Uri DefaultHost { get; } = new("wss://gnative.copera.ai");

    public Uri Host { get; init; } = DefaultHost;

    /// <summary><c>&lt;host&gt;/v1/push?account=&lt;hash&gt;&amp;device=&lt;uuid&gt;</c>.</summary>
    public Uri Url(string accountHash, string deviceId)
    {
        var builder = new UriBuilder(Host)
        {
            Path = "/v1/push",
            Query = $"account={Uri.EscapeDataString(accountHash)}&device={Uri.EscapeDataString(deviceId)}",
        };
        return builder.Uri;
    }
}
