using System.Text.Json;
using System.Text.Json.Nodes;

namespace GNative.Core.AI;

/// <summary>Dictionary-style navigation of the provider JSON (the Swift <c>JSONObject</c> helpers).</summary>
internal static class JsonNav
{
    /// <summary>The JSON object in <paramref name="text"/>, or null when it is not valid JSON or not an object.</summary>
    public static JsonObject? ParseObject(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            // ArgumentException: a hostile object with a repeated key.
            return null;
        }
    }

    public static JsonObject? ParseObject(byte[] utf8)
    {
        try
        {
            return JsonNode.Parse(utf8) as JsonObject;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            return null;
        }
    }

    public static JsonNode? ParseNode(string text)
    {
        try
        {
            return JsonNode.Parse(text);
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            return null;
        }
    }

    public static string? String(this JsonObject json, string key) =>
        json[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public static JsonObject? Object(this JsonObject json, string key) => json[key] as JsonObject;

    public static JsonArray? Array(this JsonObject json, string key) => json[key] as JsonArray;

    public static bool? Bool(this JsonObject json, string key) =>
        json[key] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

    /// <summary>The string of an array item, or null when the item is not a string.</summary>
    public static string? AsString(this JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>Serializer options that keep text readable (no <c>\u0027</c> for an apostrophe) and compact.</summary>
    public static JsonSerializerOptions Compact { get; } = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static string Serialize(JsonNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.ToJsonString(Compact);
    }
}
