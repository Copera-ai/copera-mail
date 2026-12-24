using System.Text;

namespace GNative.Core.AI;

internal readonly record struct SseEvent(string? Event, string Data);

/// <summary>Incremental Server-Sent Events reader (only the <c>event</c> and <c>data</c> fields).</summary>
internal sealed class SseParser
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly List<byte> _line = [];
    private readonly List<string> _data = [];
    private string? _event;

    /// <summary>Feeds bytes (cut anywhere, even in the middle of a UTF-8 character) and returns the complete events.</summary>
    public IReadOnlyList<SseEvent> Push(ReadOnlySpan<byte> bytes)
    {
        var events = new List<SseEvent>();
        foreach (var value in bytes)
        {
            if (value == 0x0A)
            {
                if (_line.Count > 0 && _line[^1] == 0x0D)
                {
                    _line.RemoveAt(_line.Count - 1);
                }

                Handle(events);
                _line.Clear();
            }
            else
            {
                _line.Add(value);
            }
        }

        return events;
    }

    private static string Text(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private void Handle(List<SseEvent> events)
    {
        if (_line.Count == 0)
        {
            if (_data.Count > 0 || _event is not null)
            {
                events.Add(new SseEvent(_event, string.Join('\n', _data)));
                _event = null;
                _data.Clear();
            }

            return;
        }

        if (_line[0] == 0x3A)
        {
            return;
        }

        var line = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_line);
        var field = line;
        ReadOnlySpan<byte> value = [];
        var colon = line.IndexOf((byte)0x3A);
        if (colon >= 0)
        {
            field = line[..colon];
            value = line[(colon + 1)..];
            if (value.Length > 0 && value[0] == 0x20)
            {
                value = value[1..];
            }
        }

        switch (Text(field))
        {
            case "event":
                _event = Text(value);
                break;
            case "data":
                _data.Add(Text(value));
                break;
            default:
                break;
        }
    }
}

/// <summary>Turns each SSE event into zero or more chunks. Stateful parsers (the OpenAI one remembers it already reported the model) are used by a single stream.</summary>
internal interface ISseEventParser
{
    IReadOnlyList<AIChunk> Parse(SseEvent sseEvent);
}
