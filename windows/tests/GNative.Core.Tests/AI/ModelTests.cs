using System.Text.Json.Nodes;
using GNative.Core.AI;
using static GNative.Core.Tests.AI.AITestHelpers;

namespace GNative.Core.Tests.AI;

// Port of Tests/GNAITests/ModelTests.swift (tables, catalog, effort and fast mode in the request body).
public sealed class ModelTableTests
{
    [Fact]
    public void AnthropicTables()
    {
        var opus = ModelTables.Anthropic("claude-opus-5-5");
        Assert.Equal(ModelTables.AllEfforts, opus.EffortLevels);
        Assert.Equal(Effort.Medium, opus.DefaultEffort);
        Assert.True(opus.Fast);

        // A date suffix changes nothing, but "claude-opus-5" does not match "claude-opus-5-5".
        Assert.True(ModelTables.Anthropic("claude-opus-5-5-20260101").Fast);
        Assert.True(ModelTables.Anthropic("claude-opus-5").Fast);
        Assert.False(ModelTables.Anthropic("claude-sonnet-5-5").Fast);
        Assert.Equal(Effort.High, ModelTables.Anthropic("claude-sonnet-5-5").DefaultEffort);
        Assert.Empty(ModelTables.Anthropic("claude-haiku-4-5-20251001").EffortLevels);
        Assert.Empty(ModelTables.Anthropic("unknown-model").EffortLevels);
        foreach (var id in new[] { "claude-sonnet-4-6", "claude-opus-4-6" })
        {
            Assert.Equal(ModelTables.NoXHighEfforts, ModelTables.Anthropic(id).EffortLevels);
            Assert.Equal(Effort.High, ModelTables.Anthropic(id).DefaultEffort);
        }

        Assert.Equal(ModelTables.BasicEfforts, ModelTables.Anthropic("claude-opus-4-5").EffortLevels);
        foreach (var id in new[] { "claude-opus-4-7", "claude-opus-4-8", "claude-fable-5", "claude-fable-5-1", "claude-opus-5", "claude-sonnet-5", "claude-haiku-5-5" })
        {
            Assert.Equal(ModelTables.AllEfforts, ModelTables.Anthropic(id).EffortLevels);
        }

        foreach (var id in new[] { "claude-sonnet-4-5", "claude-haiku-4-5" })
        {
            Assert.Empty(ModelTables.Anthropic(id).EffortLevels);
        }

        Assert.True(ModelTables.Anthropic("claude-opus-4-8").Fast);
        Assert.False(ModelTables.Anthropic("claude-opus-4-7").Fast);
    }

    [Fact]
    public void ClaudeCliNeverOffersFast()
    {
        Assert.False(ModelCapabilities.For(ProviderKind.ClaudeCli, "opus").Fast);
        Assert.True(ModelCapabilities.For(ProviderKind.ClaudeCli, "opus").SupportsEffort(Effort.Max));
        Assert.Empty(ModelCapabilities.For(ProviderKind.ClaudeCli, "claude-haiku-4-5").EffortLevels);
        Assert.Equal(ModelTables.BasicEfforts, ModelCapabilities.For(ProviderKind.ClaudeCli, string.Empty).EffortLevels);
    }

    [Fact]
    public void OpenAIReasoningModelsOnly()
    {
        Assert.True(ModelCapabilities.For(ProviderKind.OpenAI, "gpt-5-mini").SupportsEffort(Effort.Minimal));
        Assert.True(ModelCapabilities.For(ProviderKind.OpenAI, "o3").SupportsEffort(Effort.High));
        Assert.False(ModelCapabilities.For(ProviderKind.OpenAI, "o3").SupportsEffort(Effort.Minimal));
        Assert.Empty(ModelCapabilities.For(ProviderKind.OpenAI, "gpt-4o").EffortLevels);
        Assert.Empty(ModelCapabilities.For(ProviderKind.OpenAI, "gpt-5-chat-latest").EffortLevels);
        Assert.Empty(ModelCapabilities.For(ProviderKind.OpenAICompatible, "llama3").EffortLevels);
    }

    [Fact]
    public void ChatFilter()
    {
        foreach (var id in new[] { "gpt-5", "gpt-4o-mini", "o3", "chatgpt-4o-latest" })
        {
            Assert.True(ModelCatalog.IsOpenAIChatModel(id), id);
        }

        var others = new[]
        {
            "text-embedding-3-small", "whisper-1", "gpt-4o-transcribe", "gpt-image-1", "dall-e-3", "gpt-4o-realtime-preview",
            "gpt-3.5-turbo-instruct", "omni-moderation-latest",
        };
        foreach (var id in others)
        {
            Assert.False(ModelCatalog.IsOpenAIChatModel(id), id);
        }
    }

    [Fact]
    public void LiveEffortParsing()
    {
        var some = (JsonObject)JsonNode.Parse("""{"effort": {"low": {"supported": true}, "high": {"supported": true}, "max": {"supported": false}}}""")!;
        Assert.Equal([Effort.Low, Effort.High], ModelCatalog.LiveEffort(some));
        Assert.Empty(ModelCatalog.LiveEffort((JsonObject)JsonNode.Parse("""{"effort": {"supported": false}}""")!)!);
        Assert.Null(ModelCatalog.LiveEffort([]));
        Assert.Null(ModelCatalog.LiveEffort((JsonObject)JsonNode.Parse("""{"effort": {"supported": true}}""")!));
    }

    [Fact]
    public void NoLevelLeaksIntoAProviderThatRejectsIt()
    {
        var ids = new[] { "claude-opus-5-5", "claude-sonnet-4-6", "claude-haiku-4-5", "opus", string.Empty, "gpt-5", "o3", "llama3" };
        foreach (var id in ids)
        {
            foreach (var kind in new[] { ProviderKind.Anthropic, ProviderKind.ClaudeCli, ProviderKind.CodexCli })
            {
                var levels = ModelCapabilities.For(kind, id).EffortLevels;
                Assert.DoesNotContain(Effort.Minimal, levels);
                Assert.DoesNotContain(Effort.Ultra, levels);
            }

            var openAI = ModelCapabilities.For(ProviderKind.OpenAI, id).EffortLevels;
            Assert.All(openAI, level => Assert.True(ModelTables.BasicEfforts.Contains(level) || level == Effort.Minimal));
        }

        // The levels of Anthropic's /v1/models can only be the five of the API, even if the server lists another.
        var hostile = (JsonObject)JsonNode.Parse("""{"effort": {"minimal": {"supported": true}, "ultra": {"supported": true}, "low": {"supported": true}}}""")!;
        Assert.Equal([Effort.Low], ModelCatalog.LiveEffort(hostile));
    }

    [Fact]
    public void SelectionDefaultsAndTasks()
    {
        var selection = ModelSelection.Defaults(ProviderKind.Anthropic);
        Assert.Equal("claude-sonnet-5-5", selection.ModelFor(AITask.Draft));
        Assert.Equal("claude-haiku-5-5", selection.ModelFor(AITask.Summarize));
        Assert.Equal("claude-haiku-5-5", selection.ModelFor(AITask.MoreIdeas));
        Assert.Equal(new ModelSelection(string.Empty, string.Empty), ModelSelection.Defaults(ProviderKind.CodexCli));
    }

    [Fact]
    public void CapsCompareByValue()
    {
        Assert.Equal(ModelTables.Anthropic("claude-opus-5-5"), ModelTables.Anthropic("claude-opus-5-5-20260101"));
        Assert.NotEqual(ModelTables.Anthropic("claude-opus-5-5"), ModelTables.Anthropic("claude-sonnet-5-5"));
    }
}

public sealed class ModelCatalogTests
{
    private const string AnthropicPage2 =
        """{"data": [{"id": "claude-haiku-4-5-20251001", "display_name": "Claude Haiku 4.5"}], "has_more": false, "last_id": "claude-haiku-4-5-20251001"}""";

    private const string AnthropicPage1 = """
        {"data": [{"id": "claude-opus-5-5", "display_name": "Claude Opus 5.5",
         "capabilities": {"effort": {"low": {"supported": true}, "medium": {"supported": true}, "high": {"supported": false}}}}],
         "has_more": true, "last_id": "claude-opus-5-5"}
        """;

    [Fact]
    public async Task AnthropicListsAllPagesWithDisplayNamesCapsAndCache()
    {
        using var stub = new StubHandler(request =>
            request.Url.Query.Contains("after_id=claude-opus-5-5", StringComparison.Ordinal) ? StubBehavior.JsonReply(AnthropicPage2) : StubBehavior.JsonReply(AnthropicPage1));
        var catalog = new ModelCatalog(stub.Client);
        var config = new ListConfig(ProviderKind.Anthropic, "https://catalog-anthropic.test", new ApiKey("sk-ant-test"));
        var list = await catalog.ModelsAsync(config);
        Assert.Equal(ModelSource.Live, list.Source);
        Assert.Equal(2, list.Models.Count);
        Assert.Equal("Claude Opus 5.5", list.Models[0].DisplayName);

        // The server's capabilities beat the built-in table.
        Assert.Equal([Effort.Low, Effort.Medium], list.Models[0].Caps.EffortLevels);
        Assert.True(list.Models[0].Caps.Fast);
        Assert.Empty(list.Models[1].Caps.EffortLevels);
        var first = stub.Requests[0];
        Assert.Equal("sk-ant-test", first.Header("x-api-key"));
        Assert.Equal("2023-06-01", first.Header("anthropic-version"));

        // Second call: cache, no network.
        Assert.Equal(ModelSource.Cached, (await catalog.ModelsAsync(config)).Source);
        Assert.Equal(2, stub.Requests.Count);

        // "Refresh": back to the server (2 more pages).
        Assert.Equal(ModelSource.Live, (await catalog.ModelsAsync(config, refresh: true)).Source);
        Assert.Equal(4, stub.Requests.Count);
    }

    [Fact]
    public async Task TheCacheExpiresAfterItsValidity()
    {
        var clock = new ManualClock();
        using var stub = new StubHandler(_ => StubBehavior.JsonReply(AnthropicPage2));
        var catalog = new ModelCatalog(stub.Client, TimeSpan.FromMinutes(10), clock);
        var config = new ListConfig(ProviderKind.Anthropic, "https://catalog-ttl.test", new ApiKey("k"));
        Assert.Equal(ModelSource.Live, (await catalog.ModelsAsync(config)).Source);
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(ModelSource.Cached, (await catalog.ModelsAsync(config)).Source);
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(ModelSource.Live, (await catalog.ModelsAsync(config)).Source);
        catalog.Clear();
        Assert.Equal(ModelSource.Live, (await catalog.ModelsAsync(config)).Source);
    }

    [Fact]
    public async Task AnthropicFallsBackToTheStaticList()
    {
        using var failing = new StubHandler(_ => StubBehavior.Reply(500));
        using var down = new StubHandler(_ => StubBehavior.Failure);
        foreach (var stub in new[] { failing, down })
        {
            var catalog = new ModelCatalog(stub.Client);
            var config = new ListConfig(ProviderKind.Anthropic, "https://catalog-fallback.test", new ApiKey("k"));
            var list = await catalog.ModelsAsync(config, refresh: true);
            Assert.Equal(ModelSource.StaticList, list.Source);
            Assert.Equal(
                ["claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5", "claude-fable-5-1", "claude-opus-5", "claude-sonnet-5"],
                list.Models.Select(model => model.Id));
            Assert.Equal("Claude Opus 5.5", list.Models[0].DisplayName);
        }

        // Without a key the server is not even asked.
        var before = failing.Requests.Count;
        var withoutKey = new ListConfig(ProviderKind.Anthropic, "https://catalog-fallback.test");
        Assert.Equal(ModelSource.StaticList, (await new ModelCatalog(failing.Client).ModelsAsync(withoutKey, refresh: true)).Source);
        Assert.Equal(before, failing.Requests.Count);
    }

    [Fact]
    public async Task OpenAIListsOnlyChatModelsAndCompatibleListsEverything()
    {
        using var stub = new StubHandler(request =>
        {
            if (request.Url.AbsolutePath == "/local/models")
            {
                return StubBehavior.JsonReply("""{"data": [{"id": "llama3.2:3b"}, {"id": "qwen3"}]}""");
            }

            return StubBehavior.JsonReply("""
                {"data": [{"id": "text-embedding-3-small"}, {"id": "gpt-5"}, {"id": "whisper-1"},
                          {"id": "o3"}, {"id": "gpt-4o-mini"}, {"id": "dall-e-3"}]}
                """);
        });
        var catalog = new ModelCatalog(stub.Client);
        var openAI = new ListConfig(ProviderKind.OpenAI, "https://catalog-openai.test/v1", new ApiKey("sk-test"));
        var list = await catalog.ModelsAsync(openAI);
        Assert.Equal(ModelSource.Live, list.Source);
        Assert.Equal(["gpt-4o-mini", "gpt-5", "o3"], list.Models.Select(model => model.Id));
        Assert.True(list.Models[1].Caps.SupportsEffort(Effort.Minimal));
        Assert.Empty(list.Models[0].Caps.EffortLevels);
        Assert.Equal("Bearer sk-test", stub.Requests[0].Header("authorization"));

        var compatible = new ListConfig(ProviderKind.OpenAICompatible, "https://catalog-openai.test/local/");
        var local = await catalog.ModelsAsync(compatible);
        Assert.Equal(ModelSource.Live, local.Source);
        Assert.Equal(2, local.Models.Count);
        Assert.Empty(local.Models[0].Caps.EffortLevels);

        // A compatible server that is down, or without a URL: an empty list (the UI keeps the free field).
        using var downStub = new StubHandler(_ => StubBehavior.Failure);
        var downCatalog = new ModelCatalog(downStub.Client);
        foreach (var config in new[] { new ListConfig(ProviderKind.OpenAICompatible, "https://catalog-local-down.test/v1"), new ListConfig(ProviderKind.OpenAICompatible) })
        {
            var empty = await downCatalog.ModelsAsync(config, refresh: true);
            Assert.Equal(ModelSource.StaticList, empty.Source);
            Assert.Empty(empty.Models);
        }
    }

    [Fact]
    public async Task CliLists()
    {
        using var client = new HttpClient();
        var catalog = new ModelCatalog(client);
        var claude = await catalog.ModelsAsync(new ListConfig(ProviderKind.ClaudeCli));
        Assert.Equal("Default (CLI setting)", claude.Models[0].DisplayName);
        Assert.Equal(string.Empty, claude.Models[0].Id);
        var ids = claude.Models.Select(model => model.Id).ToList();
        Assert.Contains("opus", ids);
        Assert.Contains("claude-sonnet-5-5", ids);
        Assert.All(claude.Models, model => Assert.False(model.Caps.Fast));

        using var dir = new TempDirectory();
        var file = dir.File("models_cache.json");
        File.WriteAllText(file, """
            {"models": [
              {"slug": "m-one", "display_name": "M One", "visibility": "list", "default_reasoning_level": "low",
               "supported_reasoning_levels": [{"effort": "low"}, {"effort": "high"}]},
              {"slug": "m-hidden", "visibility": "hide"}
            ]}
            """);
        var codex = await catalog.ModelsAsync(new ListConfig(ProviderKind.CodexCli, CodexModelsFile: file));
        Assert.Equal(2, codex.Models.Count);
        Assert.Equal("M One", codex.Models[^1].DisplayName);
        Assert.Equal([Effort.Low, Effort.High], codex.Models[^1].Caps.EffortLevels);
        Assert.Equal(Effort.Low, codex.Models[^1].Caps.DefaultEffort);

        // Missing file: only the default.
        var missing = await catalog.ModelsAsync(new ListConfig(ProviderKind.CodexCli, CodexModelsFile: dir.File("nope.json")));
        Assert.Single(missing.Models);
    }

    [Fact]
    public void TheCodexFileFollowsCodexHomeThenTheHomeFolder()
    {
        Assert.Equal(Path.Combine("/x", "models_cache.json"), ModelCatalog.DefaultCodexFile(new Dictionary<string, string> { ["CODEX_HOME"] = "/x", ["HOME"] = "/h" }));
        Assert.Equal(Path.Combine("/h", ".codex", "models_cache.json"), ModelCatalog.DefaultCodexFile(new Dictionary<string, string> { ["HOME"] = "/h" }));
        Assert.Equal(Path.Combine("C:/u", ".codex", "models_cache.json"), ModelCatalog.DefaultCodexFile(new Dictionary<string, string> { ["USERPROFILE"] = "C:/u" }));
        Assert.Null(ModelCatalog.DefaultCodexFile(new Dictionary<string, string>()));
    }
}

internal sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan span) => _now += span;
}

public sealed class EffortBodyTests
{
    private static string AnthropicStream(string speed) =>
        "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"model\":\"claude-opus-5-5\",\"usage\":{\"speed\":\"" + speed + "\"}}}\n\n"
        + "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"ok\"}}\n\n"
        + "event: message_stop\ndata: {\"type\":\"message_stop\"}\n\n";

    private static AnthropicProvider Provider(StubHandler stub, string model) =>
        new AnthropicProvider(new ApiKey("k"), stub.Client).WithBaseUrl("https://effort.test").WithModel(model);

    [Fact]
    public async Task AnthropicBodyHasEffortAndSpeedOnlyWhenChosenAndSupported()
    {
        using var stub = new StubHandler(_ => StubBehavior.Sse(AnthropicStream("standard")));
        async Task Run(string model, AIRequest request) => await AIStreams.CollectTextAsync(Provider(stub, model).Stream(request));
        var draft = SimpleRequest(AITask.Draft);

        // Nothing chosen: no output_config, no speed, no beta.
        await Run("claude-opus-5-5", draft);

        // Effort and fast on a model that takes both.
        await Run("claude-opus-5-5", draft.WithEffort(Effort.XHigh).WithFast(true));

        // Sonnet: takes effort, not fast.
        await Run("claude-sonnet-5-5", draft.WithEffort(Effort.Max).WithFast(true));

        // Haiku 4.5: neither.
        await Run("claude-haiku-4-5", draft.WithEffort(Effort.High).WithFast(true));

        // A level the model lacks (xhigh on Sonnet 4.6) is dropped.
        await Run("claude-sonnet-4-6", draft.WithEffort(Effort.XHigh));

        var sent = stub.Requests;
        Assert.Equal(5, sent.Count);
        Assert.True(Json(sent[0])["output_config"] is null && Json(sent[0])["speed"] is null);
        Assert.Null(sent[0].Header("anthropic-beta"));
        Assert.Equal("xhigh", (string?)Json(sent[1])["output_config"]!["effort"]);
        Assert.Equal("fast", (string?)Json(sent[1])["speed"]);
        Assert.Equal("fast-mode-2026-02-01", sent[1].Header("anthropic-beta"));
        Assert.Equal("max", (string?)Json(sent[2])["output_config"]!["effort"]);
        Assert.True(Json(sent[2])["speed"] is null && sent[2].Header("anthropic-beta") is null);
        Assert.True(Json(sent[3])["output_config"] is null && Json(sent[3])["speed"] is null && sent[3].Header("anthropic-beta") is null);
        Assert.Null(Json(sent[4])["output_config"]);

        // thinking is never sent.
        Assert.All(sent, request => Assert.Null(Json(request)["thinking"]));
    }

    [Fact]
    public async Task LiveCapabilitiesOverrideTheTableForTheRequest()
    {
        var info = new ModelInfo("claude-future-9", "Future", new ModelCaps { EffortLevels = [Effort.Low, Effort.Ultra], DefaultEffort = null, Fast = false });
        using var stub = new StubHandler(_ => StubBehavior.Sse(AnthropicStream("standard")));
        var provider = Provider(stub, "claude-future-9").WithModelInfo([info]);
        await AIStreams.CollectTextAsync(provider.Stream(SimpleRequest(AITask.Draft).WithEffort(Effort.Low)));
        Assert.Equal("low", (string?)Json(stub.Requests[0])["output_config"]!["effort"]);
    }

    [Fact]
    public async Task Fast429RetriesAtStandardSpeedAndReportsIt()
    {
        using var stub = new StubHandler(request =>
            (string?)Json(request)["speed"] == "fast"
                ? StubBehavior.Reply(429, headers: new Dictionary<string, string> { ["Retry-After"] = "1" })
                : StubBehavior.Sse(AnthropicStream("standard")));
        var got = await CollectAsync(Provider(stub, "claude-opus-5-5").Stream(SimpleRequest(AITask.Draft).WithEffort(Effort.High).WithFast(true)));
        Assert.Equal<AIChunk>(
            [AIChunk.Speed(SpeedReport.FellBackToStandard), AIChunk.Model("claude-opus-5-5"), AIChunk.Speed(SpeedReport.Standard), AIChunk.Text("ok"), AIChunk.Done],
            got);
        var sent = stub.Requests;
        Assert.Equal(2, sent.Count);
        Assert.Equal("fast", (string?)Json(sent[0])["speed"]);
        Assert.Null(Json(sent[1])["speed"]);
        Assert.Null(sent[1].Header("anthropic-beta"));

        // The effort stays in the repeated request.
        Assert.Equal("high", (string?)Json(sent[1])["output_config"]!["effort"]);
    }

    [Fact]
    public async Task AStandard429IsNotRetriedAndFastUsageIsReported()
    {
        using var limited = new StubHandler(_ => StubBehavior.Reply(429));
        Assert.Equal(AIError.RateLimited(), await StreamErrorAsync(Provider(limited, "claude-opus-5-5").Stream(SimpleRequest(AITask.Draft))));
        Assert.Single(limited.Requests);

        using var fast = new StubHandler(_ => StubBehavior.Sse(AnthropicStream("fast")));
        var got = await CollectAsync(Provider(fast, "claude-opus-5-5").Stream(SimpleRequest(AITask.Draft).WithFast(true)));
        Assert.Contains(AIChunk.Speed(SpeedReport.Fast), got);
    }

    [Fact]
    public async Task OpenAISendsReasoningEffortOnlyForReasoningModels()
    {
        var done = "data: {\"model\":\"m\",\"choices\":[{\"delta\":{\"content\":\"ok\"}}]}\n\ndata: [DONE]\n\n";
        using var stub = new StubHandler(_ => StubBehavior.Sse(done));
        const string Base = "https://effort-openai.test/v1";
        OpenAIProvider Make(string model) => OpenAIProvider.OpenAI(new ApiKey("k"), stub.Client).WithBaseUrl(Base).WithModel(model);
        var minimal = SimpleRequest(AITask.Draft).WithEffort(Effort.Minimal);
        await AIStreams.CollectTextAsync(Make("gpt-5").Stream(minimal));
        await AIStreams.CollectTextAsync(Make("gpt-4o").Stream(minimal));
        await AIStreams.CollectTextAsync(Make("gpt-5").Stream(SimpleRequest(AITask.Draft)));

        // Compatible: never.
        var compatible = OpenAIProvider.Compatible(Base, "gpt-5", stub.Client);
        await AIStreams.CollectTextAsync(compatible.Stream(minimal));
        var sent = stub.Requests;
        Assert.Equal(4, sent.Count);
        Assert.Equal("minimal", (string?)Json(sent[0])["reasoning_effort"]);
        Assert.All(sent.Skip(1), request => Assert.Null(Json(request)["reasoning_effort"]));
    }
}
