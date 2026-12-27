using System.Runtime.CompilerServices;
using System.Text.Json;
using GNative.Core.Accounts;
using GNative.Core.Imap;
using GNative.Core.Smtp;
using GNative.Core.Sync;

namespace GNative.Core.Tests.Sync;

/// <summary>The id and label contract of Gmail over IMAP (shared/vectors/imap-ids.json), header mapping and the connector's error text rules.</summary>
public class MappingTests
{
    private static JsonElement Vector([CallerFilePath] string here = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(here)!);
        for (var i = 0; i < 4; i++)
        {
            dir = dir.Parent!;
        }

        return JsonDocument.Parse(File.ReadAllText(Path.Combine(dir.FullName, "shared", "vectors", "imap-ids.json"))).RootElement;
    }

    [Fact]
    public void MessageAndThreadIdsAreLowercaseHexOfTheGmailIds()
    {
        var count = 0;
        foreach (var item in Vector().GetProperty("ids").EnumerateArray())
        {
            var data = new ImapFetchData
            {
                Uid = 1,
                GmMsgId = ulong.Parse(item.GetProperty("gmMsgId").GetString()!, System.Globalization.CultureInfo.InvariantCulture),
                GmThreadId = ulong.Parse(item.GetProperty("gmThrId").GetString()!, System.Globalization.CultureInfo.InvariantCulture),
            };
            var record = HeaderMapping.Record(data, inAllMail: true);
            Assert.NotNull(record);
            Assert.Equal(item.GetProperty("messageId").GetString(), record.MessageId);
            Assert.Equal(item.GetProperty("threadId").GetString(), record.ThreadId);
            Assert.Equal(ulong.Parse(item.GetProperty("gmMsgId").GetString()!, System.Globalization.CultureInfo.InvariantCulture), HeaderMapping.DecimalId(record.MessageId));
            count++;
        }

        Assert.True(count >= 5);
    }

    [Fact]
    public void LabelsAndFlagsBecomeStoreLabelIds()
    {
        var count = 0;
        foreach (var item in Vector().GetProperty("labels").EnumerateArray())
        {
            var labels = item.GetProperty("labels").EnumerateArray().Select(value => value.GetString()!).ToList();
            var flags = item.GetProperty("flags").EnumerateArray().Select(value => value.GetString()!).ToList();
            var expect = item.GetProperty("expect").EnumerateArray().Select(value => value.GetString()!).ToList();
            var got = LabelMapping.LabelIds(labels, flags).Order(StringComparer.Ordinal).ToList();
            Assert.True(expect.SequenceEqual(got), item.GetProperty("name").GetString());
            count++;
        }

        Assert.True(count >= 5);
    }

    [Fact]
    public void ARecordWithoutItsIdentityIsSkipped()
    {
        Assert.Null(HeaderMapping.Record(new ImapFetchData { GmMsgId = 1, GmThreadId = 1 }, inAllMail: true));
        Assert.Null(HeaderMapping.Record(new ImapFetchData { Uid = 1, GmThreadId = 1 }, inAllMail: true));
    }

    [Fact]
    public void HeadersBecomeTheRecordsFieldsAndBinsDoNotGetAUid()
    {
        var raw = "From: Carol Test <carol@example.test>\r\nTo: alice@example.test\r\nSubject: Plans\r\nMessage-ID: <abc@example.test>\r\nIn-Reply-To: <prev@example.test>\r\nReferences: <first@example.test> <prev@example.test>\r\nList-Id: <list.example.test>\r\nDate: Tue, 14 Nov 2023 22:13:20 +0000\r\n\r\n"u8.ToArray();
        var data = new ImapFetchData { Uid = 7, GmMsgId = 255, GmThreadId = 16, Flags = ["\\Seen"], Labels = ["\\Inbox"], HeaderFields = raw, Size = 321 };
        var inAll = HeaderMapping.Record(data, inAllMail: true)!;
        Assert.Equal(7u, inAll.AllMailUid);
        Assert.Equal("ff", inAll.MessageId);
        Assert.Equal("10", inAll.ThreadId);
        Assert.Equal("Plans", inAll.Subject);
        Assert.Equal("carol@example.test", inAll.From?.Email);
        Assert.Equal("<abc@example.test>", inAll.RfcMessageId);
        Assert.Equal("<prev@example.test>", inAll.InReplyTo);
        Assert.Equal(["<first@example.test>", "<prev@example.test>"], inAll.References);
        Assert.Equal(321, inAll.SizeEstimate);
        Assert.Equal(["INBOX"], inAll.LabelIds);

        var inBin = HeaderMapping.Record(data, inAllMail: false, binLabel: "TRASH")!;
        Assert.Null(inBin.AllMailUid);
        Assert.Contains("TRASH", inBin.LabelIds);
    }

    [Fact]
    public void SpecialUseMailboxesAreFoundByTheirAttributesNotTheirNames()
    {
        var names = MailboxNames.From(
        [
            new ImapListEntry("INBOX", []),
            new ImapListEntry("[Gmail]/Todos os e-mails", ["\\All"]),
            new ImapListEntry("[Gmail]/Lixeira", ["\\Trash"]),
            new ImapListEntry("[Gmail]/Spam", ["\\Junk"]),
            new ImapListEntry("[Gmail]/Rascunhos", ["\\Drafts"]),
            new ImapListEntry("[Gmail]/Enviados", ["\\Sent"]),
        ]);
        Assert.Equal("[Gmail]/Todos os e-mails", names.AllMail);
        Assert.Equal("[Gmail]/Lixeira", names.Trash);
        Assert.Equal("[Gmail]/Rascunhos", names.Drafts);
        Assert.Equal("[Gmail]/Enviados", names.Sent);
        Assert.Equal("[Gmail]/Lixeira", names.Bin("TRASH"));
        Assert.Null(names.Bin("INBOX"));
        Assert.Equal("[Gmail]/All Mail", MailboxNames.From([]).AllMail);
    }

    [Fact]
    public void LabelsWrittenToTheServerLeaveOutFlagsAndSystemMailboxes()
    {
        Assert.Equal("\\Inbox", LabelMapping.GmailLabel("INBOX"));
        Assert.Equal("Work/Clients", LabelMapping.GmailLabel("Work/Clients"));
        Assert.All(new[] { "UNREAD", "STARRED", "SENT", "DRAFT", "TRASH", "SPAM" }, id => Assert.Null(LabelMapping.GmailLabel(id)));
    }
}

public class UidRangeTests
{
    [Fact]
    public void AdjacentUidsMergeIntoRanges()
    {
        var ranges = ImapUidRange.Compress([9, 1, 2, 3, 5, 5, 8]);
        Assert.Equal(["1:3", "5", "8:9"], ranges.Select(range => range.ToString()));
        Assert.Empty(ImapUidRange.Compress([]));
    }

    [Fact]
    public void AnOpenRangeNeverMergesAndPrintsAStar()
    {
        var open = ImapUidRange.From(40);
        Assert.True(open.IsOpenEnded);
        Assert.Equal("40:*", open.ToString());
    }

    [Fact]
    public void ChunksAreCutBySizeAndEachIsOneFetch()
    {
        var chunks = ImapUidRange.Chunks(Enumerable.Range(1, 25).Select(value => (uint)value), 10);
        Assert.Equal(["1:10", "11:20", "21:25"], chunks.Select(chunk => string.Join(',', chunk)));
        Assert.Equal(["1,3"], ImapUidRange.Chunks([3u, 1u], 10).Select(chunk => string.Join(',', chunk)));
    }
}

public class ConnectorErrorTests
{
    [Theory]
    [InlineData("[AUTHENTICATIONFAILED] Invalid credentials (Failure)", AccountConnectorError.WrongPassword)]
    [InlineData("Application-specific password required", AccountConnectorError.WrongPassword)]
    [InlineData("IMAP access is disabled for your domain. Contact your administrator", AccountConnectorError.ImapDisabled)]
    [InlineData("Your administrator has not enabled IMAP", AccountConnectorError.ImapDisabled)]
    [InlineData("imap is not allowed", AccountConnectorError.ImapDisabled)]
    [InlineData("account disabled", AccountConnectorError.WrongPassword)]
    [InlineData("", AccountConnectorError.WrongPassword)]
    public void ServerTextTellsAWrongPasswordFromADisabledImap(string text, AccountConnectorError expected) =>
        Assert.Equal(expected, AccountConnectorException.Classify(new ImapException(ImapErrorKind.AuthenticationFailed, ImapFailureCode.AuthenticationFailed, text)));

    [Fact]
    public void NetworkAndOtherFailuresKeepTheirOwnKinds()
    {
        Assert.Equal(AccountConnectorError.Network, AccountConnectorException.Classify(new ImapException(ImapErrorKind.Connection)));
        Assert.Equal(AccountConnectorError.Network, AccountConnectorException.Classify(new ImapException(ImapErrorKind.Timeout)));
        Assert.Equal(AccountConnectorError.Other, AccountConnectorException.Classify(new ImapException(ImapErrorKind.ProtocolViolation)));
        Assert.Equal(AccountConnectorError.Network, AccountConnectorException.Classify(new SmtpException(SmtpErrorKind.Connection)));
        Assert.Equal(AccountConnectorError.WrongPassword, AccountConnectorException.Classify(new SmtpException(SmtpErrorKind.AuthenticationFailed)));
    }

    [Fact]
    public void TheErrorsNeverCarryTheServerTextInTheirMessage()
    {
        var error = new ImapException(ImapErrorKind.AuthenticationFailed, ImapFailureCode.AuthenticationFailed, "secret-looking server text");
        Assert.DoesNotContain("secret-looking", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-looking", new SmtpException(SmtpErrorKind.AuthenticationFailed, serverText: "secret-looking server text").Message, StringComparison.Ordinal);
    }
}
