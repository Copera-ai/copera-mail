namespace GNative.Core.Push;

/// <summary>Where the installation's push device id is kept (a file on Windows; the shell decides the path).</summary>
public interface IDeviceIdStore
{
    string? Load();

    void Save(string deviceId);
}

public sealed class InMemoryDeviceIdStore : IDeviceIdStore
{
    private string? _value;

    public string? Load() => _value;

    public void Save(string deviceId) => _value = deviceId;
}

/// <summary>One small text file holding the device id.</summary>
public sealed class FileDeviceIdStore(string path) : IDeviceIdStore
{
    public string? Load()
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(string deviceId)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, deviceId);
    }
}

public static class DeviceIdentity
{
    /// <summary>A UUID generated once per installation and reused on every reconnect (the relay keeps one connection per device).</summary>
    public static string StableId(IDeviceIdStore store)
    {
        var existing = store.Load();
        if (existing is not null && Guid.TryParse(existing, out _))
        {
            return existing;
        }

        var fresh = Guid.NewGuid().ToString("D").ToLowerInvariant();
        store.Save(fresh);
        return fresh;
    }
}
