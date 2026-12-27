using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GNative.Core.Preferences;

/// <summary>Where the preference JSON lives: a key (<c>gn.pref.panel.general</c>) and the JSON text of its value.</summary>
public interface IPreferencesBackend
{
    string? Read(string key);

    void Write(string key, string json);

    void Remove(string key);
}

/// <summary>Keeps everything in memory (tests, fixtures).</summary>
public sealed class MemoryPreferencesBackend : IPreferencesBackend
{
    private readonly ConcurrentDictionary<string, string> _values = new(StringComparer.Ordinal);

    public string? Read(string key) => _values.TryGetValue(key, out var value) ? value : null;

    public void Write(string key, string json) => _values[key] = json;

    public void Remove(string key) => _values.TryRemove(key, out _);
}

/// <summary>
/// One JSON file (<c>%LOCALAPPDATA%\Copera Mail Data\preferences.json</c>), an object whose keys are the <c>gn.pref.*</c> names. Every write
/// goes to a temporary file that replaces the real one, so a crash never leaves half a file. An unreadable file is moved aside
/// (<c>.bad</c>) and the app starts from its defaults.
/// </summary>
public sealed class JsonFilePreferencesBackend : IPreferencesBackend
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly JsonObject _root;

    public JsonFilePreferencesBackend(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _path = path;
        _root = Load(path);
    }

    public string? Read(string key)
    {
        lock (_gate)
        {
            if (!_root.TryGetPropertyValue(key, out var node) || node is null)
            {
                return null;
            }

            // A value that is not JSON (a damaged edit) is kept as a string and handed back as it is.
            return node is JsonValue value && value.TryGetValue<string>(out var raw) ? raw : node.ToJsonString();
        }
    }

    public void Write(string key, string json)
    {
        lock (_gate)
        {
            _root[key] = Parse(json);
            Save();
        }
    }

    public void Remove(string key)
    {
        lock (_gate)
        {
            if (_root.Remove(key))
            {
                Save();
            }
        }
    }

    private static JsonNode? Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return JsonValue.Create(json);
        }
    }

    private static JsonObject Load(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject root)
            {
                return root;
            }
        }
        catch (JsonException)
        {
            // Falls through to the quarantine below.
        }
        catch (IOException)
        {
            return [];
        }

        try
        {
            File.Move(path, path + ".bad", overwrite: true);
        }
        catch (IOException)
        {
            // Nothing more to do: the next save replaces the file.
        }

        return [];
    }

    private void Save()
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, _root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, _path, overwrite: true);
    }
}
