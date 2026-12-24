using System.Text.Json.Nodes;

namespace GNative.Core.AI;

/// <summary>Anthropic: Messages API with SSE streaming, using the user's own key.</summary>
public sealed class AnthropicProvider : IAIProvider
{
    /// <summary>Model of the writing tasks.</summary>
    public const string DefaultModel = "claude-sonnet-5-5";

    /// <summary>Model of the short tasks (summary, suggested replies).</summary>
    public const string DefaultShortModel = "claude-haiku-5-5";

    private const string ApiVersion = "2023-06-01";

    /// <summary>Beta header of fast mode.</summary>
    private const string FastModeBeta = "fast-mode-2026-02-01";

    private readonly ApiKey _apiKey;
    private readonly HttpClient _http;
    private string _baseUrl = "https://api.anthropic.com";
    private string _model = DefaultModel;
    private string _shortModel = DefaultShortModel;
    private TimeSpan _idleTimeout = AIHttp.DefaultIdleTimeout;
    private Dictionary<string, ModelCaps> _known = [];

    public AnthropicProvider(ApiKey apiKey, HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(apiKey);
        ArgumentNullException.ThrowIfNull(http);
        _apiKey = apiKey;
        _http = http;
    }

    /// <summary>Uses the capabilities of the live list (<see cref="ModelCatalog"/>) to decide what to send (effort, fast mode).</summary>
    public AnthropicProvider WithModelInfo(IEnumerable<ModelInfo> models)
    {
        ArgumentNullException.ThrowIfNull(models);
        var copy = Copy();
        var known = new Dictionary<string, ModelCaps>(StringComparer.Ordinal);
        foreach (var model in models)
        {
            known.TryAdd(model.Id, model.Caps);
        }

        copy._known = known;
        return copy;
    }

    /// <summary>Another API root (tests with a fake server, proxies).</summary>
    public AnthropicProvider WithBaseUrl(string baseUrl)
    {
        var copy = Copy();
        copy._baseUrl = baseUrl.TrimEnd('/');
        return copy;
    }

    public AnthropicProvider WithModel(string model)
    {
        var copy = Copy();
        copy._model = model;
        return copy;
    }

    public AnthropicProvider WithShortModel(string model)
    {
        var copy = Copy();
        copy._shortModel = model;
        return copy;
    }

    public AnthropicProvider WithIdleTimeout(TimeSpan idle)
    {
        var copy = Copy();
        copy._idleTimeout = idle;
        return copy;
    }

    private AnthropicProvider Copy() => (AnthropicProvider)MemberwiseClone();

    private string ModelFor(AIRequest request) => request.Task.IsShort() ? _shortModel : _model;

    private HttpRequestMessage Post(Uri url, AIRequest request, string model, Effort? effort, bool fast)
    {
        var messages = new JsonArray();
        foreach (var message in request.Messages)
        {
            messages.Add(new JsonObject { ["role"] = message.RoleName, ["content"] = message.Content });
        }

        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = request.MaxTokens,
            ["system"] = request.System,
            ["messages"] = messages,
            ["stream"] = true,
        };
        if (effort is { } level)
        {
            body["output_config"] = new JsonObject { ["effort"] = level.RawValue() };
        }

        var http = new HttpRequestMessage(HttpMethod.Post, url);
        http.Headers.TryAddWithoutValidation("x-api-key", _apiKey.Expose());
        http.Headers.TryAddWithoutValidation("anthropic-version", ApiVersion);
        if (fast)
        {
            body["speed"] = "fast";
            http.Headers.TryAddWithoutValidation("anthropic-beta", FastModeBeta);
        }

        http.Content = AIHttp.JsonContent(JsonNav.Serialize(body));
        return http;
    }

    public IAsyncEnumerable<AIChunk> Stream(AIRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelFor(request);
        var caps = _known.TryGetValue(model, out var live) ? live : ModelTables.Anthropic(model);

        // Effort and fast mode only go if the model accepts them; otherwise the API answers 400.
        var fast = request.Fast && caps.Fast;
        Effort? effort = request.Effort is { } asked && caps.SupportsEffort(asked) ? asked : null;
        if (!Uri.TryCreate(_baseUrl + "/v1/messages", UriKind.Absolute, out var url) || (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp))
        {
            return AIStreams.Failing(AIError.NotConfigured("base URL"));
        }

        // On a fast-mode 429, the same request without speed (standard price and queue).
        Func<HttpRequestMessage>? fallback = fast ? () => Post(url, request, model, effort, fast: false) : null;
        return AIHttp.Stream(_http, () => Post(url, request, model, effort, fast), fallback, _idleTimeout, new AnthropicEventParser(), cancellationToken);
    }

    public Task<string> TestAsync(CancellationToken cancellationToken = default)
    {
        var probe = AIProbe.Request();
        return AIProbe.RunAsync(Stream(probe, cancellationToken), ModelFor(probe), cancellationToken);
    }
}

internal sealed class AnthropicEventParser : ISseEventParser
{
    public IReadOnlyList<AIChunk> Parse(SseEvent sseEvent)
    {
        if (sseEvent.Data.Length == 0)
        {
            return [];
        }

        var json = JsonNav.ParseObject(sseEvent.Data) ?? throw new AIException(AIError.BadResponse("invalid JSON in SSE event"));
        switch (json.String("type"))
        {
            case "message_start":
                return Start(json.Object("message"));
            case "content_block_delta":
                var delta = json.Object("delta");
                return delta?.String("type") == "text_delta" && delta.String("text") is { Length: > 0 } text ? [AIChunk.Text(text)] : [];
            case "message_stop":
                return [AIChunk.Done];
            case "error":
                throw new AIException(MapError(json.Object("error")?.String("type")));
            default:
                return [];
        }
    }

    private static List<AIChunk> Start(JsonObject? message)
    {
        var chunks = new List<AIChunk>();
        if (message?.String("model") is { } model)
        {
            chunks.Add(AIChunk.Model(model));
        }

        switch (message?.Object("usage")?.String("speed"))
        {
            case "fast":
                chunks.Add(AIChunk.Speed(SpeedReport.Fast));
                break;
            case "standard":
                chunks.Add(AIChunk.Speed(SpeedReport.Standard));
                break;
            default:
                break;
        }

        return chunks;
    }

    private static AIError MapError(string? type) => type switch
    {
        "authentication_error" or "permission_error" => AIError.Unauthorized,
        "rate_limit_error" => AIError.RateLimited(),
        "overloaded_error" => AIError.Http(529),
        _ => AIError.BadResponse("the provider reported an error"),
    };
}
