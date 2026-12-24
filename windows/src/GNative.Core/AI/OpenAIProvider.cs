using System.Text.Json.Nodes;

namespace GNative.Core.AI;

/// <summary>OpenAI and compatible servers (Ollama, LM Studio, OpenRouter, Groq): Chat Completions with streaming.</summary>
public sealed class OpenAIProvider : IAIProvider
{
    /// <summary>Default model of the writing tasks on OpenAI (change with <see cref="WithModel"/>).</summary>
    public const string DefaultModel = "gpt-5";

    /// <summary>Default model of the short tasks on OpenAI.</summary>
    public const string DefaultShortModel = "gpt-5-mini";

    private readonly bool _isOpenAI;
    private readonly ApiKey? _apiKey;
    private readonly HttpClient _http;
    private string _baseUrl;
    private string _model;
    private string _shortModel;
    private TimeSpan _idleTimeout = AIHttp.DefaultIdleTimeout;

    private OpenAIProvider(bool isOpenAI, ApiKey? apiKey, string baseUrl, string model, string shortModel, HttpClient http)
    {
        _isOpenAI = isOpenAI;
        _apiKey = apiKey;
        _baseUrl = baseUrl;
        _model = model;
        _shortModel = shortModel;
        _http = http;
    }

    /// <summary>OpenAI proper, with a key.</summary>
    public static OpenAIProvider OpenAI(ApiKey apiKey, HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(apiKey);
        ArgumentNullException.ThrowIfNull(http);
        return new OpenAIProvider(true, apiKey, "https://api.openai.com/v1", DefaultModel, DefaultShortModel, http);
    }

    /// <summary>A compatible server: base URL (with the <c>/v1</c>, like <c>http://localhost:11434/v1</c>), model and optional key.</summary>
    /// <exception cref="AIException"><see cref="AIErrorKind.NotConfigured"/> if the URL or the model are empty.</exception>
    public static OpenAIProvider Compatible(string baseUrl, string model, HttpClient http, ApiKey? apiKey = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new AIException(AIError.NotConfigured("base URL"));
        }

        if (string.IsNullOrWhiteSpace(model))
        {
            throw new AIException(AIError.NotConfigured("model"));
        }

        return new OpenAIProvider(false, apiKey, baseUrl.TrimEnd('/'), model, model, http);
    }

    /// <summary>Another API root (tests with a fake server).</summary>
    public OpenAIProvider WithBaseUrl(string baseUrl)
    {
        var copy = Copy();
        copy._baseUrl = baseUrl.TrimEnd('/');
        return copy;
    }

    /// <summary>Changes the writing model (on a compatible server also the short one, unless <see cref="WithShortModel"/> follows).</summary>
    public OpenAIProvider WithModel(string model)
    {
        var copy = Copy();
        if (!_isOpenAI)
        {
            copy._shortModel = model;
        }

        copy._model = model;
        return copy;
    }

    public OpenAIProvider WithShortModel(string model)
    {
        var copy = Copy();
        copy._shortModel = model;
        return copy;
    }

    public OpenAIProvider WithIdleTimeout(TimeSpan idle)
    {
        var copy = Copy();
        copy._idleTimeout = idle;
        return copy;
    }

    private OpenAIProvider Copy() => (OpenAIProvider)MemberwiseClone();

    private string ModelFor(AIRequest request) => request.Task.IsShort() ? _shortModel : _model;

    public IAsyncEnumerable<AIChunk> Stream(AIRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Uri.TryCreate(_baseUrl + "/chat/completions", UriKind.Absolute, out var url) || (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp))
        {
            return AIStreams.Failing(AIError.NotConfigured("base URL"));
        }

        var model = ModelFor(request);
        return AIHttp.Stream(_http, () => Post(url, request, model), null, _idleTimeout, new OpenAIEventParser(), cancellationToken);
    }

    private HttpRequestMessage Post(Uri url, AIRequest request, string model)
    {
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = request.System } };
        foreach (var message in request.Messages)
        {
            messages.Add(new JsonObject { ["role"] = message.RoleName, ["content"] = message.Content });
        }

        var body = new JsonObject { ["model"] = model, ["messages"] = messages, ["stream"] = true };

        // OpenAI refuses max_tokens on the new models; compatible servers still only know it.
        body[_isOpenAI ? "max_completion_tokens" : "max_tokens"] = request.MaxTokens;

        // reasoning_effort only on OpenAI reasoning models; compatible ones may refuse the field.
        if (_isOpenAI && request.Effort is { } effort && ModelCapabilities.For(ProviderKind.OpenAI, model).SupportsEffort(effort))
        {
            body["reasoning_effort"] = effort.RawValue();
        }

        var http = new HttpRequestMessage(HttpMethod.Post, url) { Content = AIHttp.JsonContent(JsonNav.Serialize(body)) };
        if (_apiKey is not null)
        {
            http.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _apiKey.Expose());
        }

        return http;
    }

    public Task<string> TestAsync(CancellationToken cancellationToken = default)
    {
        var probe = AIProbe.Request();
        return AIProbe.RunAsync(Stream(probe, cancellationToken), ModelFor(probe), cancellationToken);
    }
}

internal sealed class OpenAIEventParser : ISseEventParser
{
    private bool _modelSent;

    public IReadOnlyList<AIChunk> Parse(SseEvent sseEvent)
    {
        var data = sseEvent.Data.Trim();
        if (data.Length == 0)
        {
            return [];
        }

        if (data == "[DONE]")
        {
            return [AIChunk.Done];
        }

        var json = JsonNav.ParseObject(data) ?? throw new AIException(AIError.BadResponse("invalid JSON in SSE event"));
        if (json.Object("error") is { } error)
        {
            throw new AIException((error.String("code") ?? error.String("type")) switch
            {
                "invalid_api_key" => AIError.Unauthorized,
                "rate_limit_exceeded" or "insufficient_quota" => AIError.RateLimited(),
                _ => AIError.BadResponse("the provider reported an error"),
            });
        }

        var chunks = new List<AIChunk>();
        if (!_modelSent && json.String("model") is { Length: > 0 } model)
        {
            _modelSent = true;
            chunks.Add(AIChunk.Model(model));
        }

        var delta = (json.Array("choices")?.FirstOrDefault() as JsonObject)?.Object("delta");
        if (delta?.String("content") is { Length: > 0 } text)
        {
            chunks.Add(AIChunk.Text(text));
        }

        return chunks;
    }
}
