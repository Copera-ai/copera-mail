using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace GNative.Core.Preferences;

/// <summary>
/// Enums by camelCase name, except those that carry their own converter (an options converter would win over the attribute).
/// </summary>
internal sealed class NamedEnumConverterFactory : JsonConverterFactory
{
    private readonly JsonStringEnumConverter _names = new(JsonNamingPolicy.CamelCase, allowIntegerValues: false);

    public override bool CanConvert(Type typeToConvert)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        return typeToConvert.IsEnum && typeToConvert.GetCustomAttribute<JsonConverterAttribute>() is null;
    }

    public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        _names.CreateConverter(typeToConvert, options);
}

/// <summary>
/// JSON that survives change: missing fields take the default, a field with an unknown or wrong value takes the default, and
/// corrupted data gives the default as a whole.
/// </summary>
public static class TolerantCoding
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    public static T Decode<T>(T fallback, string? json)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(fallback);
        if (json is null)
        {
            return fallback;
        }

        JsonObject? stored;
        try
        {
            stored = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return fallback;
        }

        if (stored is null || JsonSerializer.SerializeToNode(fallback, Options) is not JsonObject defaults)
        {
            return fallback;
        }

        var merged = DeepMerge(defaults, stored);
        if (TryDecode<T>(merged) is { } whole)
        {
            return whole;
        }

        // Some field is wrong: keep the fields that decode, one by one, over the defaults.
        var current = defaults;
        foreach (var (key, value) in stored)
        {
            var trial = (JsonObject)current.DeepClone();
            trial[key] = value?.DeepClone();
            if (TryDecode<T>(trial) is not null)
            {
                current = trial;
            }
        }

        return TryDecode<T>(current) ?? fallback;
    }

    public static string Encode<T>(T value) => JsonSerializer.Serialize(value, Options);

    private static JsonSerializerOptions CreateOptions() => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        Converters =
        {
            new NamedEnumConverterFactory(),
            new ValueListConverterFactory(),
        },
    };

    private static T? TryDecode<T>(JsonNode node)
        where T : class
    {
        try
        {
            return node.Deserialize<T>(Options);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static JsonObject DeepMerge(JsonObject baseObject, JsonObject over)
    {
        var result = (JsonObject)baseObject.DeepClone();
        foreach (var (key, value) in over)
        {
            if (value is JsonObject inner && result[key] is JsonObject current)
            {
                result[key] = DeepMerge(current, inner);
            }
            else
            {
                result[key] = value?.DeepClone();
            }
        }

        return result;
    }
}
