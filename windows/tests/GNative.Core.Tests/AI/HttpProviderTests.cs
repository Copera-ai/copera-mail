using System.Text.Json;
using GNative.Core.AI;
using static GNative.Core.Tests.AI.AITestHelpers;

namespace GNative.Core.Tests.AI;

// Port of Tests/GNAITests/HTTPProviderTests.swift (Anthropic, OpenAI, SSE parser, secrets).
internal static class SseFixtures
{
    public const string Anthropic = """
        event: message_start
        data: {"type":"message_start","message":{"model":"claude-sonnet-5-5"}}

        event: ping
        data: {"type":"ping"}

        event: content_block_delta
        data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Hel"}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"lo"}}

        event: message_stop
        data: {"type":"message_stop"}


        """;

    public const string OpenAI = """
        data: {"model":"gpt-5-2026","choices":[{"delta":{"role":"assistant","content":""}}]}

        data: {"model":"gpt-5-2026","choices":[{"delta":{"content":"Hi"}}]}

        data: {"model":"gpt-5-2026","choices":[{"delta":{"content":" there"},"finish_reason":"stop"}]}

        data: [DONE]


        """;
}

public sealed class AnthropicProviderTests
{
    private static AnthropicProvider Provider(StubHandler stub, string key = "k") =>
        new AnthropicProvider(new ApiKey(key), stub.Client).WithBaseUrl("https://anthropic.test");

    [Fact]
    public async Task StreamsTextAndSendsKeyAndModel()
    {
        using var stub = new StubHandler(_ => StubBehavior.Sse(SseFixtures.Anthropic));
        var provider = Provider(stub, "sk-ant-test");
        var got = await CollectAsync(provider.Stream(SimpleRequest(AITask.Draft)));
        Assert.Equal<AIChunk>([AIChunk.Model("claude-sonnet-5-5"), AIChunk.Text("Hel"), AIChunk.Text("lo"), AIChunk.Done], got);
        var sent = Assert.Single(stub.Requests);
        Assert.Equal("/v1/messages", sent.Url.AbsolutePath);
        Assert.Equal("sk-ant-test", sent.Header("x-api-key"));
        Assert.Equal("2023-06-01", sent.Header("anthropic-version"));
        Assert.Equal("application/json", sent.Header("content-type"));
        var body = Json(sent);
        Assert.Equal("claude-sonnet-5-5", (string?)body["model"]);
        Assert.True((bool?)body["stream"]);
        Assert.Equal("sys", (string?)body["system"]);
        Assert.Equal(100, (int?)body["max_tokens"]);
    }

    [Fact]
    public async Task ShortTasksUseTheSmallModelAndTestReturnsTheModel()
    {
        using var stub = new StubHandler(_ => StubBehavior.Sse(SseFixtures.Anthropic.Replace("claude-sonnet-5-5", "claude-haiku-5-5", StringComparison.Ordinal)));
        var provider = Provider(stub);
        var text = await AIStreams.CollectTextAsync(provider.Stream(AITasks.SummarizeRequest("mail")));
        Assert.Equal("Hello", text);
        Assert.Equal("claude-haiku-5-5", await provider.TestAsync());
        Assert.Equal(2, stub.Requests.Count);
        Assert.All(stub.Requests, request => Assert.Equal("claude-haiku-5-5", (string?)Json(request)["model"]));
    }

    [Fact]
    public async Task ErrorStatuses()
    {
        using var stub = new StubHandler(request => request.Header("x-api-key") switch
        {
            "bad" => StubBehavior.Reply(401, "{\"error\":\"secret body\"}"),
            "slow" => StubBehavior.Reply(429, headers: new Dictionary<string, string> { ["Retry-After"] = "7" }),
            _ => StubBehavior.Reply(500),
        });
        Task<AIError> Failure(string key) => StreamErrorAsync(Provider(stub, key).Stream(SimpleRequest(AITask.Draft)));
        Assert.Equal(AIError.Unauthorized, await Failure("bad"));
        Assert.Equal(AIError.RateLimited(TimeSpan.FromSeconds(7)), await Failure("slow"));
        Assert.Equal(AIError.Http(500), await Failure("boom"));

        // The provider's body never reaches the error.
        Assert.DoesNotContain("secret body", (await Failure("bad")).Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InStreamErrorEventMapsToRateLimit()
    {
        using var stub = new StubHandler(_ => StubBehavior.Sse("event: error\ndata: {\"type\":\"error\",\"error\":{\"type\":\"rate_limit_error\",\"message\":\"x\"}}\n\n"));
        Assert.Equal(AIError.RateLimited(), await StreamErrorAsync(Provider(stub).Stream(SimpleRequest(AITask.Draft))));
    }

    [Fact]
    public async Task NetworkErrorWhenNothingListens()
    {
        using var stub = new StubHandler(_ => StubBehavior.Failure);
        Assert.Equal(AIError.Network, await StreamErrorAsync(Provider(stub).Stream(SimpleRequest(AITask.Draft))));
    }

    [Fact]
    public async Task TruncatedStreamIsAnErrorNotASilentSuccess()
    {
        var body = "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"par\"}}\n\n";
        using var stub = new StubHandler(_ => StubBehavior.Sse(body));
        var error = await StreamErrorAsync(Provider(stub).Stream(SimpleRequest(AITask.Draft)));
        Assert.Equal(AIErrorKind.BadResponse, error.Kind);
    }

    [Fact]
    public async Task IdleTimeoutWhenTheServerNeverAnswers()
    {
        using var stub = new StubHandler(_ => StubBehavior.Silent);
        var provider = Provider(stub).WithIdleTimeout(TimeSpan.FromMilliseconds(200));
        Assert.Equal(AIError.Timeout, await StreamErrorAsync(provider.Stream(SimpleRequest(AITask.Draft))));
    }

    [Fact]
    public async Task DroppingTheStreamClosesTheConnection()
    {
        var sseEvent = "data: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"a\"}}\n\n";
        using var stub = new StubHandler(_ => StubBehavior.ChunksThenHang(sseEvent));
        var provider = Provider(stub);

        // The consumer leaves the loop after the first chunk: the enumerator is disposed and the call must be closed.
        AIChunk? first = null;
        await foreach (var chunk in provider.Stream(SimpleRequest(AITask.Draft)))
        {
            first = chunk;
            break;
        }

        Assert.Equal(AIChunk.Text("a"), first);
        Assert.True(await EventuallyAsync(() => stub.StoppedCount >= 1), "connection not closed");
    }

    [Fact]
    public async Task CancellingTheTokenClosesTheConnectionAndStaysACancellation()
    {
        var sseEvent = "data: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"a\"}}\n\n";
        using var stub = new StubHandler(_ => StubBehavior.ChunksThenHang(sseEvent));
        using var cts = new CancellationTokenSource();
        var seen = new List<AIChunk>();
        var run = async () =>
        {
            await foreach (var chunk in Provider(stub).Stream(SimpleRequest(AITask.Draft), cts.Token))
            {
                seen.Add(chunk);
                await cts.CancelAsync();
            }
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(run);
        Assert.Single(seen);
        Assert.True(await EventuallyAsync(() => stub.StoppedCount >= 1), "connection not closed");
    }

    [Fact]
    public async Task ABadBaseUrlFailsTheStreamNotTheCall()
    {
        using var stub = new StubHandler(_ => StubBehavior.Reply(200));
        var provider = Provider(stub).WithBaseUrl("not a url");
        var stream = provider.Stream(SimpleRequest(AITask.Draft));
        Assert.Equal(AIError.NotConfigured("base URL"), await StreamErrorAsync(stream));
        Assert.Empty(stub.Requests);
    }
}

public sealed class OpenAIProviderTests
{
    [Fact]
    public async Task StreamsWithBearerAndCompletionTokenLimit()
    {
        using var stub = new StubHandler(_ => StubBehavior.Sse(SseFixtures.OpenAI));
        var provider = OpenAIProvider.OpenAI(new ApiKey("sk-test"), stub.Client).WithBaseUrl("https://openai.test/v1");
        var got = await CollectAsync(provider.Stream(SimpleRequest(AITask.Draft)));
        Assert.Equal<AIChunk>([AIChunk.Model("gpt-5-2026"), AIChunk.Text("Hi"), AIChunk.Text(" there"), AIChunk.Done], got);
        var sent = Assert.Single(stub.Requests);
        Assert.Equal("/v1/chat/completions", sent.Url.AbsolutePath);
        Assert.Equal("Bearer sk-test", sent.Header("authorization"));
        var body = Json(sent);
        Assert.Equal("gpt-5", (string?)body["model"]);
        Assert.True((bool?)body["stream"]);
        Assert.Equal(100, (int?)body["max_completion_tokens"]);
        var messages = body["messages"]!.AsArray();
        Assert.Equal(2, messages.Count);
        Assert.Equal("system", (string?)messages[0]!["role"]);
        Assert.Equal("sys", (string?)messages[0]!["content"]);
        Assert.Equal("user", (string?)messages[1]!["role"]);
        Assert.Equal("hello", (string?)messages[1]!["content"]);
    }

    [Fact]
    public async Task CompatibleWithoutKeyUsesMaxTokensAndItsModel()
    {
        using var stub = new StubHandler(_ => StubBehavior.Sse(SseFixtures.OpenAI.Replace("gpt-5-2026", "llama3", StringComparison.Ordinal)));
        var provider = OpenAIProvider.Compatible("https://openai-compatible.test/v1/", "llama3", stub.Client);

        // No key: no Authorization header.
        Assert.Equal("Hi there", await AIStreams.CollectTextAsync(provider.Stream(SimpleRequest(AITask.Summarize))));
        Assert.Equal("llama3", await provider.TestAsync());
        Assert.Equal(2, stub.Requests.Count);
        Assert.All(stub.Requests, request => Assert.Null(request.Header("authorization")));

        // Compatible servers only know max_tokens.
        foreach (var request in stub.Requests)
        {
            var body = Json(request);
            Assert.NotNull(body["max_tokens"]);
            Assert.Null(body["max_completion_tokens"]);
            Assert.Equal("llama3", (string?)body["model"]);
        }
    }

    [Fact]
    public void CompatibleRequiresUrlAndModel()
    {
        using var client = new HttpClient();
        Assert.Equal(AIError.NotConfigured("base URL"), Assert.Throws<AIException>(() => OpenAIProvider.Compatible(string.Empty, "m", client)).Error);
        Assert.Equal(AIError.NotConfigured("model"), Assert.Throws<AIException>(() => OpenAIProvider.Compatible("http://x/v1", " ", client)).Error);
    }

    [Fact]
    public async Task Errors()
    {
        using var stub = new StubHandler(request => request.Header("authorization") == "Bearer bad" ? StubBehavior.Reply(401) : StubBehavior.Reply(429));
        foreach (var (key, expected) in new[] { ("bad", AIError.Unauthorized), ("slow", AIError.RateLimited()) })
        {
            var provider = OpenAIProvider.OpenAI(new ApiKey(key), stub.Client).WithBaseUrl("https://openai-errors.test/v1");
            Assert.Equal(expected, await StreamErrorAsync(provider.Stream(SimpleRequest(AITask.Draft))));
        }
    }

    [Fact]
    public async Task InStreamErrorsAreMapped()
    {
        using var stub = new StubHandler(_ => StubBehavior.Sse("data: {\"error\":{\"code\":\"invalid_api_key\"}}\n\n"));
        var provider = OpenAIProvider.OpenAI(new ApiKey("k"), stub.Client).WithBaseUrl("https://openai-inerror.test/v1");
        Assert.Equal(AIError.Unauthorized, await StreamErrorAsync(provider.Stream(SimpleRequest(AITask.Draft))));
    }

    [Fact]
    public void SecretsAndContentStayOutOfDescriptions()
    {
        var key = new ApiKey("sk-very-secret");
        Assert.DoesNotContain("very-secret", $"{key} {key.ToString()} {JsonSerializer.Serialize(key)}", StringComparison.Ordinal);
        var request = new AIRequest(AITask.Draft, "SYSTEM-TEXT", [AIMessage.User("PRIVATE EMAIL BODY")], 1);
        foreach (var text in new[] { request.ToString(), request.Messages[0].ToString() })
        {
            Assert.DoesNotContain("PRIVATE", text, StringComparison.Ordinal);
            Assert.DoesNotContain("SYSTEM-TEXT", text, StringComparison.Ordinal);
        }
    }
}

public sealed class SseParserTests
{
    [Fact]
    public void ParsesEventsSplitAnywhere()
    {
        var raw = System.Text.Encoding.UTF8.GetBytes("event: a\r\ndata: one\r\n\r\n: comment\ndata: x\ndata: y\n\ndata: ação\n\n");
        for (var cut = 0; cut <= raw.Length; cut++)
        {
            var parser = new SseParser();
            var events = parser.Push(raw.AsSpan(0, cut)).ToList();
            events.AddRange(parser.Push(raw.AsSpan(cut)));
            Assert.True(events.Count == 3, $"cut {cut}");
            Assert.Equal(new SseEvent("a", "one"), events[0]);
            Assert.Equal("x\ny", events[1].Data);
            Assert.Equal("ação", events[2].Data);
        }
    }

    [Fact]
    public void InvalidUtf8FallsBackToLatin1InsteadOfFailing()
    {
        var parser = new SseParser();
        var events = parser.Push([.. "data: a"u8, 0xE9, .. "\n\n"u8]);
        Assert.Equal("a\u00e9", Assert.Single(events).Data);
    }
}
