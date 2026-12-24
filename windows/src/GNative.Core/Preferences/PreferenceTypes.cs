using System.Text.Json;
using System.Text.Json.Serialization;
using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Preferences;

/// <summary>The Text Size slider: 9 marks, index 0 to 8. Anything out of range is clamped.</summary>
[JsonConverter(typeof(TextSizeConverter))]
public readonly record struct TextSize
{
    public const int Steps = 9;

    public TextSize(int step)
    {
        Step = Math.Min(Math.Max(step, 0), Steps - 1);
    }

    public static TextSize Standard => new(1);

    public int Step { get; }
}

public sealed class TextSizeConverter : JsonConverter<TextSize>
{
    public override TextSize Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var number))
        {
            throw new JsonException("Expected a whole number.");
        }

        return new TextSize(number);
    }

    public override void Write(Utf8JsonWriter writer, TextSize value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteNumberValue(value.Step);
    }
}

/// <summary>A sidebar favourite: a system mailbox by name ("inbox"), or a label of one account ("label:&lt;account&gt;/&lt;label id&gt;").</summary>
[JsonConverter(typeof(FavoriteMailboxConverter))]
public readonly record struct FavoriteMailbox(string Raw)
{
    public static FavoriteMailbox Inbox => new("inbox");

    public static FavoriteMailbox Starred => new("starred");

    public static FavoriteMailbox Snoozed => new("snoozed");

    public static FavoriteMailbox Drafts => new("drafts");

    public static FavoriteMailbox Sent => new("sent");

    public static FavoriteMailbox AllMail => new("allMail");

    public static FavoriteMailbox Spam => new("spam");

    public static FavoriteMailbox Trash => new("trash");

    /// <summary>The standard sidebar list.</summary>
    public static ValueList<FavoriteMailbox> Factory { get; } = [Inbox, Starred, Drafts, Sent, AllMail, Spam, Trash];

    public static FavoriteMailbox Label(AccountId account, string id) => new($"label:{account.Value}/{id}");
}

public sealed class FavoriteMailboxConverter : JsonConverter<FavoriteMailbox>
{
    public override FavoriteMailbox Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException("Expected a string.");
        }

        return new FavoriteMailbox(reader.GetString() ?? string.Empty);
    }

    public override void Write(Utf8JsonWriter writer, FavoriteMailbox value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.Raw);
    }
}

/// <summary>Reads and writes a <see cref="ValueList{T}"/> as a JSON array.</summary>
public sealed class ValueListConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        return typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(ValueList<>);
    }

    public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        var item = typeToConvert.GetGenericArguments()[0];
        return (JsonConverter?)Activator.CreateInstance(typeof(ValueListConverter<>).MakeGenericType(item));
    }

    private sealed class ValueListConverter<T> : JsonConverter<ValueList<T>>
    {
        public override ValueList<T>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var items = JsonSerializer.Deserialize<List<T>>(ref reader, options) ?? throw new JsonException("Expected an array.");
            return items.ToValueList();
        }

        public override void Write(Utf8JsonWriter writer, ValueList<T> value, JsonSerializerOptions options)
        {
            ArgumentNullException.ThrowIfNull(writer);
            ArgumentNullException.ThrowIfNull(value);
            writer.WriteStartArray();
            foreach (var item in value)
            {
                JsonSerializer.Serialize(writer, item, options);
            }

            writer.WriteEndArray();
        }
    }
}

/// <summary>The words under the "Next Selection" popup.</summary>
public static class NextSelectionText
{
    public static string Help(this NextSelection value) => value switch
    {
        NextSelection.RowBelow => "After you archive or trash a conversation, the row below it is selected.",
        NextSelection.RowAbove => "After you archive or trash a conversation, the row above it is selected.",
        _ => "After you archive or trash a conversation, nothing is selected.",
    };
}
