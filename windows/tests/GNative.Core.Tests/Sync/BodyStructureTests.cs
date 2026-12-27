using System.Runtime.CompilerServices;
using System.Text.Json;
using GNative.Core.Imap;
using MailKit;
using MimeKit;

namespace GNative.Core.Tests.Sync;

/// <summary>shared/vectors/bodystructure.json: the cases the Mac's IMAPBodyStructure also passes.</summary>
public class BodyStructureTests
{
    private static JsonElement Cases([CallerFilePath] string here = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(here)!);
        for (var i = 0; i < 4; i++)
        {
            dir = dir.Parent!;
        }

        return JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "shared", "vectors", "bodystructure.json"))).RootElement.GetProperty("cases");
    }

    [Fact]
    public void EveryVectorCaseAgrees()
    {
        var count = 0;
        foreach (var item in Cases().EnumerateArray())
        {
            var got = BodyStructureRules.HasAttachments(item.GetProperty("structure").GetString()!);
            Assert.True(item.GetProperty("hasAttachments").GetBoolean() == got, item.GetProperty("name").GetString() + " got " + (got?.ToString() ?? "null"));
            count++;
        }

        Assert.True(count >= 12);
    }

    private static BodyPartBasic Leaf(string type, string subtype, string? name = null, string? contentId = null, string? disposition = null, string? filename = null)
    {
        var part = new BodyPartBasic(new ContentType(type, subtype), "1") { ContentId = contentId };
        if (name is not null)
        {
            part.ContentType.Parameters.Add("name", name);
        }

        if (disposition is not null)
        {
            part.ContentDisposition = new ContentDisposition(disposition);
            if (filename is not null)
            {
                part.ContentDisposition.Parameters.Add("filename", filename);
            }
        }

        return part;
    }

    private static BodyPartMultipart Multi(string subtype, params BodyPart[] children)
    {
        var part = new BodyPartMultipart(new ContentType("multipart", subtype), "1");
        foreach (var child in children)
        {
            part.BodyParts.Add(child);
        }

        return part;
    }

    [Fact]
    public void TheMailKitModelFollowsTheSameRules()
    {
        var text = new BodyPartText(new ContentType("text", "plain"), "1");
        Assert.False(BodyStructureRules.HasAttachments(text));
        Assert.True(BodyStructureRules.HasAttachments(Multi("mixed", text, Leaf("application", "pdf", "report.pdf", disposition: "attachment", filename: "report.pdf"))));
        Assert.False(BodyStructureRules.HasAttachments(Multi("related", text, Leaf("image", "png", "logo.png", contentId: "logo@x", disposition: "inline", filename: "logo.png"))));
        Assert.False(BodyStructureRules.HasAttachments(Multi("related", text, Leaf("image", "png", "image001.png", contentId: "img1@x"))));
        Assert.True(BodyStructureRules.HasAttachments(Multi("mixed", text, Leaf("image", "jpeg", "photo.jpg"))));
        Assert.True(BodyStructureRules.HasAttachments(Multi("mixed", text, new BodyPartMessage(new ContentType("message", "rfc822"), "2"))));
        Assert.False(BodyStructureRules.HasAttachments(Multi("signed", text, Leaf("application", "x-pkcs7-signature", "smime.p7s"))));
        Assert.False(BodyStructureRules.HasAttachments(Multi("mixed", text, Leaf("application", "octet-stream"))));
        Assert.False(BodyStructureRules.HasAttachments(Multi("mixed", text, Leaf("application", "pdf", "a.pdf", disposition: "inline"))));
    }

    [Fact]
    public void ATextThatIsNotAStructureIsUnknown() => Assert.Null(BodyStructureRules.HasAttachments("not a structure"));
}
