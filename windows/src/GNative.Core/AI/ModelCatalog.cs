using System.Text.Json.Nodes;

namespace GNative.Core.AI;

/// <summary>Which list to ask for.</summary>
/// <param name="Kind">The provider.</param>
/// <param name="BaseUrl">API root; null uses the official one. Required for <see cref="ProviderKind.OpenAICompatible"/> (with the <c>/v1</c>).</param>
/// <param name="ApiKey">The key, when the provider needs one.</param>
/// <param name="CodexModelsFile">Codex's models file (<c>models_cache.json</c>); null uses <c>$CODEX_HOME</c> or <c>~/.codex</c>.</param>
public sealed record ListConfig(ProviderKind Kind, string? BaseUrl = null, ApiKey? ApiKey = null, string? CodexModelsFile = null);

/// <summary>Where the list came from.</summary>
public enum ModelSource
{
    /// <summary>The server's answer, now.</summary>
    Live,

    /// <summary>The server's answer stored less than the cache validity ago.</summary>
    Cached,

    /// <summary>The built-in list (no network, server error or a provider without a listing).</summary>
    StaticList,
}

/// <summary>The result of <see cref="ModelCatalog.ModelsAsync"/>.</summary>
public sealed record ModelList(IReadOnlyList<ModelInfo> Models, ModelSource Source);

/// <summary>
/// Model lists per provider, with an in-memory cache and a static fallback. The listing never fails for the caller: with no network
/// or a server error, <see cref="ModelList.Source"/> is <see cref="ModelSource.StaticList"/> and the models are the built-in list (empty
/// for providers without a known list, where the UI keeps a free text field). Only cancelling the token throws.
/// </summary>
public sealed class ModelCatalog
{
    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(15);
    private const int MaxPages = 10;

    private readonly HttpClient _http;
    private readonly TimeSpan _ttl;
    private readonly TimeProvider _time;
    private readonly IReadOnlyDictionary<string, string> _environment;
    private readonly Lock _gate = new();
    private readonly Dictionary<(ProviderKind Kind, string Base), (DateTimeOffset At, IReadOnlyList<ModelInfo> Models)> _cache = [];

    /// <param name="http">The client for the model listings.</param>
    /// <param name="ttl">How long a live list is reused (an hour by default).</param>
    /// <param name="time">The clock of the cache (tests inject their own).</param>
    /// <param name="environment">Where <c>CODEX_HOME</c> and the home folder are read from; null uses the process environment.</param>
    public ModelCatalog(HttpClient http, TimeSpan? ttl = null, TimeProvider? time = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        _http = http;
        _ttl = ttl ?? TimeSpan.FromHours(1);
        _time = time ?? TimeProvider.System;
        _environment = environment ?? ProcessSupport.CurrentEnvironment();
    }

    /// <summary>Forgets the stored list (for example when the key changes).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _cache.Clear();
        }
    }

    /// <summary>The provider's model list. <paramref name="refresh"/> skips the cache ("Refresh" button).</summary>
    public async Task<ModelList> ModelsAsync(ListConfig config, bool refresh = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        switch (config.Kind)
        {
            case ProviderKind.ClaudeCli:
                return new ModelList(ModelTables.ClaudeCliModels(), ModelSource.StaticList);
            case ProviderKind.CodexCli:
                var file = config.CodexModelsFile ?? DefaultCodexFile(_environment);
                return new ModelList(file is null ? [CodexDefaultEntry()] : CodexModels(file), ModelSource.StaticList);
            default:
                break;
        }

        var root = (config.BaseUrl?.Trim() ?? string.Empty).TrimEnd('/');
        var key = (config.Kind, root);
        if (!refresh)
        {
            lock (_gate)
            {
                if (_cache.TryGetValue(key, out var hit) && _time.GetUtcNow() - hit.At < _ttl)
                {
                    return new ModelList(hit.Models, ModelSource.Cached);
                }
            }
        }

        try
        {
            var models = await FetchAsync(config, root.Length == 0 ? null : root, cancellationToken);
            if (models.Count > 0)
            {
                lock (_gate)
                {
                    _cache[key] = (_time.GetUtcNow(), models);
                }

                return new ModelList(models, ModelSource.Live);
            }
        }
        catch (AIException)
        {
            // Offline, a server error or no key: the built-in list below.
        }

        IReadOnlyList<ModelInfo> fallback = config.Kind switch
        {
            ProviderKind.Anthropic => ModelTables.StaticAnthropic(),
            ProviderKind.OpenAI => ModelTables.StaticOpenAI(),
            _ => [],
        };
        return new ModelList(fallback, ModelSource.StaticList);
    }

    private async Task<IReadOnlyList<ModelInfo>> FetchAsync(ListConfig config, string? baseUrl, CancellationToken cancellationToken)
    {
        switch (config.Kind)
        {
            case ProviderKind.Anthropic:
                var key = config.ApiKey ?? throw new AIException(AIError.Unauthorized);
                var root = baseUrl ?? "https://api.anthropic.com";
                var models = new List<ModelInfo>();
                string? after = null;
                for (var page = 0; page < MaxPages; page++)
                {
                    var text = $"{root}/v1/models?limit=100" + (after is null ? string.Empty : "&after_id=" + Uri.EscapeDataString(after));
                    if (!Uri.TryCreate(text, UriKind.Absolute, out var url))
                    {
                        throw new AIException(AIError.NotConfigured("base URL"));
                    }

                    var json = await AIHttp.GetJsonAsync(
                        _http,
                        () =>
                        {
                            var request = new HttpRequestMessage(HttpMethod.Get, url);
                            request.Headers.TryAddWithoutValidation("x-api-key", key.Expose());
                            request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
                            return request;
                        },
                        ListTimeout,
                        cancellationToken);
                    models.AddRange(ParseAnthropicPage(json));
                    after = json.String("last_id");
                    if (json.Bool("has_more") != true || after is null)
                    {
                        break;
                    }
                }

                return models;
            case ProviderKind.OpenAI:
            case ProviderKind.OpenAICompatible:
                var isOpenAI = config.Kind == ProviderKind.OpenAI;
                var apiRoot = baseUrl ?? (isOpenAI ? "https://api.openai.com/v1" : throw new AIException(AIError.NotConfigured("base URL")));
                if (!Uri.TryCreate(apiRoot + "/models", UriKind.Absolute, out var modelsUrl))
                {
                    throw new AIException(AIError.NotConfigured("base URL"));
                }

                var page1 = await AIHttp.GetJsonAsync(
                    _http,
                    () =>
                    {
                        var request = new HttpRequestMessage(HttpMethod.Get, modelsUrl);
                        if (config.ApiKey is { } apiKey)
                        {
                            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey.Expose());
                        }

                        return request;
                    },
                    ListTimeout,
                    cancellationToken);
                return ParseOpenAIPage(page1, filterChat: isOpenAI, config.Kind);
            default:
                return [];
        }
    }

    /// <summary>Effort levels <c>/v1/models</c> reports; null when it does not say (the table is used).</summary>
    internal static IReadOnlyList<Effort>? LiveEffort(JsonObject? capabilities)
    {
        if (capabilities?.Object("effort") is not { } effort)
        {
            return null;
        }

        var levels = new List<(Effort Level, bool Supported)>();
        foreach (var level in ModelTables.AllEfforts)
        {
            if (effort.Object(level.RawValue())?.Bool("supported") is { } supported)
            {
                levels.Add((level, supported));
            }
        }

        if (levels.Count > 0)
        {
            return levels.Where(item => item.Supported).Select(item => item.Level).ToList();
        }

        return effort.Bool("supported") == false ? [] : null;
    }

    internal static IReadOnlyList<ModelInfo> ParseAnthropicPage(JsonObject page)
    {
        var models = new List<ModelInfo>();
        foreach (var item in page.Array("data") ?? [])
        {
            if (item is not JsonObject model || model.String("id") is not { Length: > 0 } id)
            {
                continue;
            }

            var caps = ModelTables.Anthropic(id);
            if (LiveEffort(model.Object("capabilities")) is { } levels)
            {
                caps = caps with { EffortLevels = levels, DefaultEffort = levels.Count == 0 ? null : caps.DefaultEffort };
            }

            models.Add(new ModelInfo(id, model.String("display_name") ?? id, caps));
        }

        return models;
    }

    /// <summary>Chat models only: embeddings, audio, image, moderation and the like are out.</summary>
    internal static bool IsOpenAIChatModel(string id)
    {
        string[] chatPrefixes = ["gpt-", "chatgpt-", "o1", "o3", "o4"];
        string[] other =
        [
            "embedding", "whisper", "tts", "dall-e", "moderation", "transcribe", "audio", "realtime", "image", "search", "instruct",
            "davinci", "babbage",
        ];
        return chatPrefixes.Any(prefix => id.StartsWith(prefix, StringComparison.Ordinal))
            && !other.Any(word => id.Contains(word, StringComparison.Ordinal));
    }

    internal static IReadOnlyList<ModelInfo> ParseOpenAIPage(JsonObject page, bool filterChat, ProviderKind kind)
    {
        var ids = (page.Array("data") ?? []).Select(item => (item as JsonObject)?.String("id")).Where(id => !string.IsNullOrEmpty(id)).Select(id => id!);
        var kept = ids.Where(id => !filterChat || IsOpenAIChatModel(id)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return kept.Select(id => new ModelInfo(id, id, ModelCapabilities.For(kind, id))).ToList();
    }

    // Codex

    internal static ModelInfo CodexDefaultEntry() => new(string.Empty, "Default (Codex setting)", new ModelCaps());

    internal static string? DefaultCodexFile(IReadOnlyDictionary<string, string> environment)
    {
        if (environment.TryGetValue("CODEX_HOME", out var codexHome) && codexHome.Length > 0)
        {
            return Path.Combine(codexHome, "models_cache.json");
        }

        var home = environment.TryGetValue("HOME", out var unix) && unix.Length > 0
            ? unix
            : environment.TryGetValue("USERPROFILE", out var windows) && windows.Length > 0 ? windows : null;
        return home is null ? null : Path.Combine(home, ".codex", "models_cache.json");
    }

    /// <summary>The Codex list comes from the models file the CLI itself keeps (only those with <c>list</c> visibility).</summary>
    internal static IReadOnlyList<ModelInfo> CodexModels(string file)
    {
        var models = new List<ModelInfo> { new(string.Empty, CodexDefaultEntry().DisplayName, ModelTables.Codex()) };
        JsonObject? root;
        try
        {
            root = JsonNav.ParseObject(File.ReadAllBytes(file));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return models;
        }

        foreach (var item in root?.Array("models") ?? [])
        {
            if (item is not JsonObject model || (model.String("visibility") is { } visibility && visibility != "list") || model.String("slug") is not { Length: > 0 } id)
            {
                continue;
            }

            var levels = (model.Array("supported_reasoning_levels") ?? [])
                .Select(level => EffortNames.Parse((level as JsonObject)?.String("effort")))
                .Where(level => level is not null)
                .Select(level => level!.Value)
                .ToList();
            var caps = new ModelCaps { EffortLevels = levels, DefaultEffort = EffortNames.Parse(model.String("default_reasoning_level")), Fast = false };
            models.Add(new ModelInfo(id, model.String("display_name") ?? id, caps));
        }

        return models;
    }
}
