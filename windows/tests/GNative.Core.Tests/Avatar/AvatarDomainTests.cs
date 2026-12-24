using GNative.Core.Avatar;
namespace GNative.Core.Tests.Avatar;

// Ported from Tests/GNAvatarTests/AvatarUnitTests.swift (AvatarDomainTests) and GNAvatarTests.swift.
public class AvatarDomainTests
{
    [Fact]
    public void ModuleName() => Assert.Equal("GNAvatar", AvatarModule.Name);

    [Fact]
    public void Addresses()
    {
        var parsed = AvatarDomain.SplitAddress(" Ana@Mail.GitHub.com ");
        Assert.NotNull(parsed);
        Assert.Equal("ana", parsed.Value.Local);
        Assert.Equal("mail.github.com", parsed.Value.Domain);
        foreach (var bad in new[] { "nobody", "@x.com", "a@localhost", "a@1.2.3.4", "a@ex ample.com", "a@xn--\u00E9.com" })
        {
            Assert.Null(AvatarDomain.SplitAddress(bad));
        }
    }

    [Fact]
    public void OrgDomains()
    {
        Assert.Equal("github.com", AvatarDomain.OrgDomain("mail.github.com"));
        Assert.Equal("github.com", AvatarDomain.OrgDomain("github.com"));
        Assert.Equal("example.co.uk", AvatarDomain.OrgDomain("a.b.example.co.uk"));
        Assert.Equal("empresa.com.br", AvatarDomain.OrgDomain("shop.empresa.com.br"));
        Assert.Null(AvatarDomain.OrgDomain("co.uk"));
        Assert.Equal("someone.github.io", AvatarDomain.OrgDomain("someone.github.io"));
        Assert.True(AvatarDomain.Within("www.github.com", "github.com"));
        Assert.True(AvatarDomain.Within("github.com", "github.com"));
        Assert.False(AvatarDomain.Within("evilgithub.com", "github.com"));
        Assert.False(AvatarDomain.Within("github.com.evil.io", "github.com"));
    }

    [Fact]
    public void GenericDomains()
    {
        foreach (var domain in new[] { "gmail.com", "outlook.com", "yahoo.co.uk", "hotmail.fr", "live.com.br", "icloud.com", "uol.com.br" })
        {
            Assert.True(AvatarDomain.IsGeneric(domain), domain);
        }

        foreach (var domain in new[] { "github.com", "empresa.com.br", "outlook-corp.com", "livestorm.co" })
        {
            Assert.False(AvatarDomain.IsGeneric(domain), domain);
        }

        Assert.True(AvatarDomain.IsGenericDomain("Gmail.com"));
        Assert.False(AvatarDomain.IsGenericDomain("github.com"));
    }

    [Fact]
    public void AutomatedSenders()
    {
        foreach (var address in new[]
        {
            "no-reply@example.com", "NoReply@example.com", "do_not_reply@example.com", "donotreply+abc@example.com",
            "mailer-daemon@example.com", "postmaster@example.com", "bounces+123-abc@mail.example.com",
            "notifications@example.com", "no.reply@example.com",
        })
        {
            Assert.True(AutomatedSender.IsAutomated(address), address);
        }

        foreach (var address in new[] { "ana@example.com", "reply@example.com", "john.reply@example.com", "support@example.com", "not an address" })
        {
            Assert.False(AutomatedSender.IsAutomated(address), address);
        }
    }
}
