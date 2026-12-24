using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GNative.Core.Gmail;

/// <summary>The one set of serializer options of the Gmail wire format: camelCase names, nulls omitted.</summary>
internal static class GmailJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,

        // The bodies go to Google's API (and into batch parts as text), never into HTML: no need to escape + or non-ASCII letters.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);

    public static T Deserialize<T>(ReadOnlySpan<byte> data, string operation)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(data, Options)
                ?? throw GmailException.Decoding(operation, "empty JSON value");
        }
        catch (JsonException error)
        {
            throw GmailException.Decoding(operation, error.GetType().Name);
        }
    }
}

/// <summary>Gmail sends <c>internalDate</c> as a string of milliseconds; a number is accepted too. It is written back as a string.</summary>
internal sealed class StringOrNumberInt64Converter : JsonConverter<long?>
{
    public override long? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number)
        {
            return reader.GetInt64();
        }

        if (reader.TokenType == JsonTokenType.String && long.TryParse(reader.GetString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        return null;
    }

    public override void Write(Utf8JsonWriter writer, long? value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (value is { } number)
        {
            writer.WriteStringValue(number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}
