using System.Runtime.CompilerServices;
using System.Text.Json;
using GNative.Core.Mime;

namespace GNative.Core.Tests.Mime;

/// <summary>Cases both engines must agree on, read from shared/vectors.</summary>
public class SharedVectorTests
{
    private static string VectorPath(string name, [CallerFilePath] string here = "")
    {
        // here = windows/tests/GNative.Core.Tests/Mime/SharedVectorTests.cs
        var dir = new DirectoryInfo(Path.GetDirectoryName(here)!);
        for (var i = 0; i < 4; i++)
        {
            dir = dir.Parent!;
        }

        return Path.Combine(dir.FullName, "shared", "vectors", name);
    }

    private static JsonElement Cases(string name) => JsonDocument.Parse(File.ReadAllText(VectorPath(name))).RootElement.GetProperty("cases");

    [Fact]
    public void CodeVectors()
    {
        var count = 0;
        foreach (var item in Cases("codes.json").EnumerateArray())
        {
            var name = item.GetProperty("name").GetString()!;
            var links = item.GetProperty("links").EnumerateArray().Select(l => new Uri(l.GetString()!)).ToList();
            var expect = item.GetProperty("expect").GetString()!;
            var got = LoginCodeDetector.Detect(item.GetProperty("subject").GetString()!, item.GetProperty("text").GetString()!, links);
            if (expect.StartsWith("code:", StringComparison.Ordinal))
            {
                Assert.True(got?.Code == expect[5..], name);
            }
            else if (expect == "link")
            {
                Assert.True(got?.Link is not null, name);
            }
            else
            {
                Assert.True(got is null, name);
            }

            count++;
        }

        Assert.True(count >= 8);
    }

    [Fact]
    public void MimeVectors()
    {
        var count = 0;
        foreach (var item in Cases("mime.json").EnumerateArray())
        {
            var name = item.GetProperty("name").GetString()!;
            var headers = item.GetProperty("headers").EnumerateArray().Select(h => h.GetString()!);
            var raw = string.Join("\r\n", headers) + "\r\nContent-Type: text/plain\r\n\r\nbody\r\n";
            var read = MessageReader.ParseRaw(System.Text.Encoding.ASCII.GetBytes(raw));
            Assert.True(read.Subject == item.GetProperty("subject").GetString(), name);
            var from = Assert.Single(read.Headers.From);
            Assert.True(from.Address == item.GetProperty("fromAddress").GetString(), name);
            var fromName = item.GetProperty("fromName");
            Assert.True(from.Name == (fromName.ValueKind == JsonValueKind.Null ? null : fromName.GetString()), name);
            count++;
        }

        Assert.True(count >= 4);
    }
}
