using System.Text.Encodings.Web;
using System.Text.Json;
using GNative.Core.Model;

namespace GNative.Core.Store;

/// <summary>
/// The JSON the store keeps in its <c>*_json</c> columns: the same shape the Mac app writes (<c>JSONEncoder</c> with sorted keys,
/// absent optionals omitted), and tolerant reading (anything unreadable reads as the fallback, never throws).
/// </summary>
internal static class StoreJson
{
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Encode(IEnumerable<EmailAddress> addresses)
    {
        return Write(writer =>
        {
            writer.WriteStartArray();
            foreach (var address in addresses)
            {
                writer.WriteStartObject();
                writer.WriteString("email", address.Email);
                if (address.Name is not null)
                {
                    writer.WriteString("name", address.Name);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });
    }

    public static string Encode(IEnumerable<string> values)
    {
        return Write(writer =>
        {
            writer.WriteStartArray();
            foreach (var value in values)
            {
                writer.WriteStringValue(value);
            }

            writer.WriteEndArray();
        });
    }

    public static string Encode(IEnumerable<OperationChange> changes)
    {
        return Write(writer =>
        {
            writer.WriteStartArray();
            foreach (var change in changes)
            {
                writer.WriteStartObject();
                WriteStrings(writer, "add", change.Add);
                writer.WriteString("messageID", change.MessageId);
                WriteStrings(writer, "remove", change.Remove);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });
    }

    public static ValueList<EmailAddress> DecodeAddresses(string? json) =>
        Decode(json, root => root.EnumerateArray().Select(item => new EmailAddress(
            item.GetProperty("email").GetString()!,
            item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null)).ToValueList())
        ?? ValueList<EmailAddress>.Empty;

    public static ValueList<string> DecodeStrings(string? json) =>
        Decode(json, root => root.EnumerateArray().Select(item => item.GetString()!).ToValueList()) ?? ValueList<string>.Empty;

    public static ValueList<OperationChange> DecodeChanges(string? json) =>
        Decode(json, root => root.EnumerateArray().Select(item => new OperationChange(
            item.GetProperty("messageID").GetString()!,
            ReadStrings(item, "add"),
            ReadStrings(item, "remove"))).ToValueList())
        ?? ValueList<OperationChange>.Empty;

    private static ValueList<string> ReadStrings(JsonElement item, string property) =>
        item.TryGetProperty(property, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Select(value => value.GetString()!).ToValueList()
            : ValueList<string>.Empty;

    private static void WriteStrings(Utf8JsonWriter writer, string name, IEnumerable<string> values)
    {
        writer.WriteStartArray(name);
        foreach (var value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }

    private static string Write(Action<Utf8JsonWriter> body)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            body(writer);
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static T? Decode<T>(string? json, Func<JsonElement, T> read)
        where T : class
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Array ? read(document.RootElement) : null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            // Unreadable stored JSON reads as the fallback (the Swift store's try?).
            return null;
        }
    }
}
