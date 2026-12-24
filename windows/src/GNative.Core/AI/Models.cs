namespace GNative.Core.AI;

/// <summary>Where the model runs.</summary>
public enum ProviderKind
{
    Anthropic,
    OpenAI,
    OpenAICompatible,
    ClaudeCli,
    CodexCli,
}

/// <summary>What a model accepts besides the basic request.</summary>
public sealed record ModelCaps
{
    /// <summary>Effort levels accepted; empty when the model takes no effort (the UI hides the control).</summary>
    public IReadOnlyList<Effort> EffortLevels { get; init; } = [];

    /// <summary>The effort the model uses when the field is omitted ("Model default").</summary>
    public Effort? DefaultEffort { get; init; }

    /// <summary>Accepts fast mode (Anthropic API only).</summary>
    public bool Fast { get; init; }

    public bool SupportsEffort(Effort effort) => EffortLevels.Contains(effort);

    public bool Equals(ModelCaps? other) =>
        other is not null && DefaultEffort == other.DefaultEffort && Fast == other.Fast && EffortLevels.SequenceEqual(other.EffortLevels);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(DefaultEffort);
        hash.Add(Fast);
        foreach (var level in EffortLevels)
        {
            hash.Add(level);
        }

        return hash.ToHashCode();
    }
}

/// <summary>A model of the list.</summary>
/// <param name="Id">The identifier sent to the provider; empty is "the CLI default".</param>
/// <param name="DisplayName">The name shown in the list (Anthropic's <c>display_name</c>; the id when there is none).</param>
/// <param name="Caps">What the model accepts.</param>
public sealed record ModelInfo(string Id, string DisplayName, ModelCaps Caps);

/// <summary>
/// The two chosen models: the main one (draft and quick reply) and the one for quick tasks (summary and suggestions). An empty id
/// means "the CLI default" in the CLI providers.
/// </summary>
public sealed record ModelSelection(string Model, string FastModel)
{
    /// <summary>The current defaults of each provider.</summary>
    public static ModelSelection Defaults(ProviderKind kind) => kind switch
    {
        ProviderKind.Anthropic or ProviderKind.ClaudeCli => new ModelSelection(AnthropicProvider.DefaultModel, AnthropicProvider.DefaultShortModel),
        ProviderKind.OpenAI => new ModelSelection(OpenAIProvider.DefaultModel, OpenAIProvider.DefaultShortModel),
        _ => new ModelSelection(string.Empty, string.Empty),
    };

    /// <summary>The model of the task: the short ones use the second.</summary>
    public string ModelFor(AITask task) => task.IsShort() ? FastModel : Model;
}

/// <summary>Model capabilities from the built-in tables. For Anthropic with <c>/v1/models</c>, prefer <see cref="ModelInfo.Caps"/> (which use the server's <c>capabilities</c> when it reports them).</summary>
public static class ModelCapabilities
{
    public static ModelCaps For(ProviderKind kind, string id) => kind switch
    {
        ProviderKind.Anthropic => ModelTables.Anthropic(id),
        ProviderKind.OpenAI => ModelTables.OpenAI(id),
        ProviderKind.OpenAICompatible => new ModelCaps(),
        ProviderKind.ClaudeCli => ModelTables.ClaudeCli(id),
        _ => ModelTables.Codex(),
    };
}
