using System.Text.Json;

namespace GNative.Core.Tests.Web;

/// <summary>Finds and reads <c>shared/vectors/web*.json</c> (the cases both engines must agree on).</summary>
internal static class WebVectors
{
    public static JsonElement Load(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "shared", "vectors")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        using var stream = File.OpenRead(Path.Combine(directory.FullName, "shared", "vectors", name));
        return JsonDocument.Parse(stream).RootElement.Clone();
    }
}
