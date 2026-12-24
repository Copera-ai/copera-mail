using GNative.Core.Push;

namespace GNative.Core.Tests.Push;

/// <summary>Ports <c>ProtocolTests.swift</c>. The Swift device-id test (UserDefaults) becomes a store test.</summary>
public class ProtocolTests
{
    private const string ReadyFrame = "{\"type\":\"ready\",\"protocol\":1}";

    [Fact]
    public void AccountHashIsSha256OfTheLowercasedEmail()
    {
        Assert.Equal("69b1145a03334875161ea18c1373b5703aeeff144990a9f847867ff83ed5aaad", PushAccount.Hash("alice@example.test"));
        Assert.Equal(PushAccount.Hash("alice@example.test"), PushAccount.Hash("ALICE@Example.TEST"));
        Assert.Equal(64, PushAccount.Hash("x@example.test").Length);
    }

    [Fact]
    public void EndpointBuildsTheHandshakeUrl()
    {
        var url = new PushEndpoint().Url("abc", "dev-1");
        Assert.Equal("wss://gnative.copera.ai/v1/push?account=abc&device=dev-1", url.AbsoluteUri);
        var local = new PushEndpoint { Host = new Uri("ws://127.0.0.1:8787") }.Url("h", "d");
        Assert.Equal("ws://127.0.0.1:8787/v1/push?account=h&device=d", local.AbsoluteUri);
    }

    [Fact]
    public void DeviceIdIsGeneratedOnceAndKept()
    {
        var store = new InMemoryDeviceIdStore();
        var first = DeviceIdentity.StableId(store);
        Assert.True(Guid.TryParse(first, out _));
        Assert.Equal(first, DeviceIdentity.StableId(store));
        Assert.Equal(first.ToLowerInvariant(), first);
    }

    [Fact]
    public void DeviceIdSurvivesARestartThroughTheFileStore()
    {
        var path = Path.Combine(Path.GetTempPath(), "gnative-push-" + Guid.NewGuid().ToString("N"), "device-id.txt");
        try
        {
            var first = DeviceIdentity.StableId(new FileDeviceIdStore(path));
            Assert.Equal(first, DeviceIdentity.StableId(new FileDeviceIdStore(path)));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Fact]
    public void AGarbledStoredIdIsReplaced()
    {
        var store = new InMemoryDeviceIdStore();
        store.Save("not-a-uuid");
        var id = DeviceIdentity.StableId(store);
        Assert.True(Guid.TryParse(id, out _));
        Assert.Equal(id, store.Load());
    }

    [Fact]
    public void DecodesReady()
    {
        Assert.Equal(new PushMessage.Ready(1), PushCodec.Decode(ReadyFrame));
        Assert.Equal(new PushMessage.Ready(7), PushCodec.Decode("{\"type\":\"ready\",\"protocol\":7,\"extra\":true}"));
    }

    [Fact]
    public void DecodesChangedWithTextOrNumericHistoryId()
    {
        Assert.Equal(new PushMessage.Changed("9876543210"), PushCodec.Decode("{\"type\":\"gmail.changed\",\"historyId\":\"9876543210\"}"));
        Assert.Equal(new PushMessage.Changed("42"), PushCodec.Decode("{\"type\":\"gmail.changed\",\"historyId\":42}"));
        Assert.Equal(new PushMessage.Unknown(), PushCodec.Decode("{\"type\":\"gmail.changed\"}"));
        Assert.Equal(new PushMessage.Unknown(), PushCodec.Decode("{\"type\":\"gmail.changed\",\"historyId\":\"\"}"));
    }

    [Fact]
    public void DecodesTestOkAndErrors()
    {
        Assert.Equal(new PushMessage.TestOk(), PushCodec.Decode("{\"type\":\"test.ok\"}"));
        Assert.Equal(new PushMessage.ErrorFrame("invalid_json"), PushCodec.Decode("{\"type\":\"error\",\"code\":\"invalid_json\"}"));
    }

    [Fact]
    public void UnknownTypesAreIgnoredAndGarbageIsRejected()
    {
        Assert.Equal(new PushMessage.Unknown(), PushCodec.Decode("{\"type\":\"future.thing\",\"a\":1}"));
        Assert.Null(PushCodec.Decode("not json"));
        Assert.Null(PushCodec.Decode("[1,2]"));
        Assert.Null(PushCodec.Decode("{\"type\":5}"));
        Assert.Null(PushCodec.Decode("{\"type\":\"ready\",\"protocol\":\"1\"}"));
        Assert.Null(PushCodec.Decode("{\"type\":\"error\",\"code\":3}"));
        Assert.Null(PushCodec.Decode(string.Empty));
    }

    [Fact]
    public void TheTestFrameIsATestMessage()
    {
        var parsed = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(PushCodec.TestFrame);
        Assert.Equal(new Dictionary<string, string> { ["type"] = "test" }, parsed);
    }
}
