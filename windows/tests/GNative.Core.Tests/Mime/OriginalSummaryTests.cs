using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GNative.Core.Mime;

namespace GNative.Core.Tests.Mime;

/// <summary>OriginalSummary.Parse against shared/vectors/original-summary.json (the Mac suite reads the same file).</summary>
public class OriginalSummaryTests
{
    private static string VectorPath([CallerFilePath] string here = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(here)!);
        for (var i = 0; i < 4; i++)
        {
            dir = dir.Parent!;
        }

        return Path.Combine(dir.FullName, "shared", "vectors", "original-summary.json");
    }

    private static string? Str(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : e.GetString();

    private static void CheckVerdict(JsonElement expect, AuthVerdict? got, string name)
    {
        if (expect.ValueKind == JsonValueKind.Null)
        {
            Assert.True(got is null, name);
            return;
        }

        Assert.NotNull(got);
        Assert.True(got.Verdict == expect.GetProperty("verdict").GetString(), name + " verdict");
        Assert.True(got.Ip == Str(expect.GetProperty("ip")), name + " ip");
        Assert.True(got.Domain == Str(expect.GetProperty("domain")), name + " domain");
    }

    [Fact]
    public void SharedVectors()
    {
        var cases = JsonDocument.Parse(File.ReadAllText(VectorPath())).RootElement.GetProperty("cases");
        var count = 0;
        foreach (var item in cases.EnumerateArray())
        {
            var name = item.GetProperty("name").GetString()!;
            var expect = item.GetProperty("expect");
            var got = OriginalSummary.Parse(Encoding.UTF8.GetBytes(item.GetProperty("headers").GetString()!));
            Assert.True(got.MessageId == Str(expect.GetProperty("messageId")), name + " messageId");
            var date = expect.GetProperty("date");
            Assert.True(got.Date?.Unix == (date.ValueKind == JsonValueKind.Null ? null : date.GetInt64()), name + " date");
            var after = expect.GetProperty("deliveredAfter");
            Assert.True(got.DeliveredAfterSeconds == (after.ValueKind == JsonValueKind.Null ? null : after.GetInt32()), name + " deliveredAfter");
            Assert.True(got.From == Str(expect.GetProperty("from")), name + " from");
            Assert.True(got.To == Str(expect.GetProperty("to")), name + " to");
            Assert.True(got.Subject == Str(expect.GetProperty("subject")), name + " subject");
            CheckVerdict(expect.GetProperty("spf"), got.Spf, name + " spf");
            CheckVerdict(expect.GetProperty("dkim"), got.Dkim, name + " dkim");
            CheckVerdict(expect.GetProperty("dmarc"), got.Dmarc, name + " dmarc");
            count++;
        }

        Assert.True(count >= 12);
    }

    [Fact]
    public void CreatedAtShowsTheDelay()
    {
        var raw = "Received: by x; Sun, 27 Dec 2026 08:30:03 +0000\nDate: Sun, 27 Dec 2026 08:30:00 +0000\n\nbody"u8.ToArray();
        Assert.Equal("Dec 27, 2026, 8:30 AM (Delivered after 3 seconds)", OriginalSummary.Parse(raw).CreatedAt(TimeZoneInfo.Utc));
        Assert.Null(OriginalSummary.Parse("From: a@example.com\n\nbody"u8.ToArray()).CreatedAt(TimeZoneInfo.Utc));
    }

    [Theory]
    [InlineData(1, "1 second")]
    [InlineData(59, "59 seconds")]
    [InlineData(60, "1 minute")]
    [InlineData(7_200, "2 hours")]
    [InlineData(172_800, "2 days")]
    public void DurationWords(int seconds, string expected) => Assert.Equal(expected, OriginalSummary.Duration(seconds));

    [Theory]
    [InlineData("Quarterly report", "Quarterly report.eml")]
    [InlineData("Re: a/b\\c?  d", "Re a b c d.eml")]
    [InlineData("", "message.eml")]
    [InlineData("???", "message.eml")]
    public void DownloadFileNames(string subject, string expected) => Assert.Equal(expected, OriginalSummary.DownloadFileName(subject));
}
