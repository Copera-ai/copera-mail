using System.Globalization;

namespace GNative.Core.AI;

internal static class ModelTables
{
    public static readonly IReadOnlyList<Effort> AllEfforts = [Effort.Low, Effort.Medium, Effort.High, Effort.XHigh, Effort.Max];
    public static readonly IReadOnlyList<Effort> NoXHighEfforts = [Effort.Low, Effort.Medium, Effort.High, Effort.Max];
    public static readonly IReadOnlyList<Effort> BasicEfforts = [Effort.Low, Effort.Medium, Effort.High];

    /// <summary>Anthropic models with fast mode (<c>speed: "fast"</c>).</summary>
    private static readonly HashSet<string> FastModels = new(StringComparer.Ordinal) { "claude-opus-5-5", "claude-opus-5", "claude-opus-4-8" };

    /// <summary>Strips the date suffix (<c>-20260101</c>) of an Anthropic id.</summary>
    public static string StripDate(string id)
    {
        var dash = id.LastIndexOf('-');
        if (dash < 0)
        {
            return id;
        }

        var tail = id.AsSpan(dash + 1);
        return tail.Length == 8 && tail.IndexOfAnyExceptInRange('0', '9') < 0 ? id[..dash] : id;
    }

    /// <summary><c>claude-&lt;family&gt;-&lt;major&gt;[-&lt;minor&gt;]</c> gives (family, major, minor).</summary>
    public static (string Family, int Major, int Minor)? AnthropicVersion(string baseId)
    {
        if (!baseId.StartsWith("claude-", StringComparison.Ordinal))
        {
            return null;
        }

        var parts = baseId["claude-".Length..].Split('-');
        if (parts.Length < 2 || !int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var major))
        {
            return null;
        }

        var minor = parts.Length > 2 && int.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        return (parts[0], major, minor);
    }

    public static ModelCaps Anthropic(string id)
    {
        var baseId = StripDate(id);
        IReadOnlyList<Effort> levels = [];
        if (AnthropicVersion(baseId) is { } version)
        {
            levels = (version.Family, version.Major, version.Minor) switch
            {
                // Fable 5.x, Opus/Sonnet/Haiku 5.x and Opus 4.7/4.8: all five levels.
                (_, >= 5, _) or ("opus", 4, 7) or ("opus", 4, 8) => AllEfforts,

                // 4.6: no xhigh.
                ("opus", 4, 6) or ("sonnet", 4, 6) => NoXHighEfforts,
                ("opus", 4, 5) => BasicEfforts,

                // Sonnet 4.5, Haiku 4.x and the rest: no effort.
                _ => [],
            };
        }

        Effort? defaultEffort = levels.Count == 0
            ? null
            : (baseId is "claude-opus-5-5" or "claude-haiku-5-5" ? Effort.Medium : Effort.High);
        return new ModelCaps { EffortLevels = levels, DefaultEffort = defaultEffort, Fast = FastModels.Contains(baseId) };
    }

    public static ModelCaps OpenAI(string id)
    {
        IReadOnlyList<Effort> levels = [];
        if (id.StartsWith("gpt-5", StringComparison.Ordinal) && !id.Contains("chat", StringComparison.Ordinal))
        {
            levels = [Effort.Minimal, Effort.Low, Effort.Medium, Effort.High];
        }
        else if (id.StartsWith("o1", StringComparison.Ordinal) || id.StartsWith("o3", StringComparison.Ordinal) || id.StartsWith("o4", StringComparison.Ordinal))
        {
            levels = BasicEfforts;
        }

        return new ModelCaps { EffortLevels = levels, DefaultEffort = levels.Count == 0 ? null : Effort.Medium, Fast = false };
    }

    /// <summary>The <c>claude --model</c> aliases and the newest model of each.</summary>
    public static string? ClaudeAlias(string alias) => alias switch
    {
        "opus" => "claude-opus-5-5",
        "sonnet" => "claude-sonnet-5-5",
        "haiku" => "claude-haiku-5-5",
        _ => null,
    };

    public static ModelCaps ClaudeCli(string id)
    {
        ModelCaps caps;
        if (ClaudeAlias(id) is { } full)
        {
            caps = Anthropic(full);
        }
        else if (id.Length == 0)
        {
            caps = new ModelCaps { EffortLevels = BasicEfforts };
        }
        else
        {
            caps = Anthropic(id);
        }

        // The CLI has no fast mode (claude --help only has --effort).
        return caps with { Fast = false };
    }

    /// <summary>Without Codex's models file there is no way to know: the levels common to all its models.</summary>
    public static ModelCaps Codex() => new() { EffortLevels = [Effort.Low, Effort.Medium, Effort.High, Effort.XHigh] };

    public static IReadOnlyList<ModelInfo> StaticAnthropic() =>
        new (string Id, string Name)[]
        {
            ("claude-opus-5-5", "Claude Opus 5.5"),
            ("claude-sonnet-5-5", "Claude Sonnet 5.5"),
            ("claude-haiku-5-5", "Claude Haiku 5.5"),
            ("claude-fable-5-1", "Claude Fable 5.1"),
            ("claude-opus-5", "Claude Opus 5"),
            ("claude-sonnet-5", "Claude Sonnet 5"),
        }.Select(model => new ModelInfo(model.Id, model.Name, Anthropic(model.Id))).ToList();

    public static IReadOnlyList<ModelInfo> StaticOpenAI() =>
        new[] { OpenAIProvider.DefaultModel, OpenAIProvider.DefaultShortModel }.Select(id => new ModelInfo(id, id, OpenAI(id))).ToList();

    /// <summary>The Claude CLI list: the CLI default, the aliases and the same models as Anthropic.</summary>
    public static IReadOnlyList<ModelInfo> ClaudeCliModels()
    {
        var models = new List<ModelInfo> { new(string.Empty, "Default (CLI setting)", ClaudeCli(string.Empty)) };
        foreach (var (alias, name) in new[] { ("opus", "Opus (latest)"), ("sonnet", "Sonnet (latest)"), ("haiku", "Haiku (latest)") })
        {
            models.Add(new ModelInfo(alias, name, ClaudeCli(alias)));
        }

        models.AddRange(StaticAnthropic().Select(model => model with { Caps = model.Caps with { Fast = false } }));
        return models;
    }
}
