namespace GNative.Core.AI;

/// <summary>
/// The assistant the app talks to. <b>Privacy:</b> with no configured provider (<c>provider == null</c>) every method that would send
/// e-mail content fails with <see cref="AIErrorKind.NotConfigured"/> before building a request, so nothing leaves the machine; and the
/// key, the user's CLI and the model are chosen only by <see cref="AIProviderFactory"/> from what the user configured.
/// </summary>
public sealed class AIAssistant
{
    private readonly IAIProvider? _provider;

    public AIAssistant(IAIProvider? provider) => _provider = provider;

    public bool IsConfigured => _provider is not null;

    private IAIProvider Configured() => _provider ?? throw new AIException(AIError.NotConfigured("no AI provider is set up"));

    /// <summary>Draft with AI: streamed text; interpret the accumulated text with <see cref="AITasks.ParseDraft"/>.</summary>
    public IAsyncEnumerable<AIChunk> Draft(string instruction, string? context = null, string? writingInstructions = null, CancellationToken cancellationToken = default) =>
        Configured().Stream(AITasks.DraftRequest(instruction, context, writingInstructions), cancellationToken);

    /// <summary>Rewrites the user's draft following a change request (body only), streamed.</summary>
    public IAsyncEnumerable<AIChunk> Refine(
        string text, string instruction, string? context = null, string? writingInstructions = null, CancellationToken cancellationToken = default) =>
        Configured().Stream(AITasks.RefineRequest(text, instruction, context, writingInstructions), cancellationToken);

    /// <summary>Quick reply to the conversation (body only), streamed.</summary>
    public IAsyncEnumerable<AIChunk> QuickReply(
        string thread, string? instruction = null, string? writingInstructions = null, CancellationToken cancellationToken = default) =>
        Configured().Stream(AITasks.QuickReplyRequest(thread, instruction, writingInstructions), cancellationToken);

    /// <summary>Conversation summary, streamed; split the accumulated text with <see cref="AITasks.SplitHighlights"/>.</summary>
    public IAsyncEnumerable<AIChunk> Summarize(string text, CancellationToken cancellationToken = default) =>
        Configured().Stream(AITasks.SummarizeRequest(text), cancellationToken);

    /// <summary>Three short suggested replies.</summary>
    public async Task<IReadOnlyList<string>> SuggestRepliesAsync(string thread, string? writingInstructions = null, CancellationToken cancellationToken = default)
    {
        var provider = Configured();
        var text = await AIStreams.CollectTextAsync(provider.Stream(AITasks.SuggestRepliesRequest(thread, writingInstructions), cancellationToken), cancellationToken);
        return AITasks.ParseReplies(text);
    }

    /// <summary>"More ideas": three more replies, different from the ones already shown.</summary>
    public async Task<IReadOnlyList<string>> MoreIdeasAsync(
        string thread, IReadOnlyList<string> previous, string? writingInstructions = null, CancellationToken cancellationToken = default)
    {
        var provider = Configured();
        var request = AITasks.MoreIdeasRequest(thread, previous, writingInstructions);
        return AITasks.ParseReplies(await AIStreams.CollectTextAsync(provider.Stream(request, cancellationToken), cancellationToken));
    }

    /// <summary>
    /// "Compose From: Automatically select best account". First the account the thread was addressed to (no model, no network); only
    /// if none of them is a recipient is the model asked (recipients and subject, never the body). Returns null when there is nothing
    /// to decide with (no provider, a failed call, or an answer that is not one of the accounts): the caller falls back to the selected
    /// account. Only cancelling the token throws.
    /// </summary>
    public async Task<string?> ChooseSenderAsync(
        IReadOnlyList<string> accounts,
        IReadOnlyList<string> to,
        IReadOnlyList<string>? cc = null,
        string? subject = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(to);
        if (accounts.Count <= 1)
        {
            return accounts.Count == 0 ? null : accounts[0];
        }

        cc ??= [];
        if (AITasks.AccountAddressedIn(accounts, to, cc) is { } addressed)
        {
            return addressed;
        }

        if (_provider is null)
        {
            return null;
        }

        var context = new AITasks.SenderContext([.. to, .. cc], subject);
        var request = AITasks.ChooseSenderRequest(accounts, context);
        try
        {
            var text = await AIStreams.CollectTextAsync(_provider.Stream(request, cancellationToken), cancellationToken);
            return AITasks.ParseSenderChoice(text, accounts);
        }
        catch (AIException)
        {
            return null;
        }
    }
}

/// <summary>What the user chose in Settings.</summary>
public abstract record AIProviderChoice
{
    private AIProviderChoice()
    {
    }

    /// <summary>No AI.</summary>
    public static AIProviderChoice None { get; } = new NoneChoice();

    public static AIProviderChoice Anthropic(string? model = null, string? shortModel = null) => new AnthropicChoice(model, shortModel);

    public static AIProviderChoice OpenAI(string? model = null, string? shortModel = null) => new OpenAIChoice(model, shortModel);

    public static AIProviderChoice OpenAICompatible(string baseUrl, string model) => new OpenAICompatibleChoice(baseUrl, model);

    public static AIProviderChoice ClaudeCli(string? model = null, string? shortModel = null) => new ClaudeCliChoice(model, shortModel);

    public static AIProviderChoice CodexCli(string? model = null) => new CodexCliChoice(model);

    public sealed record NoneChoice : AIProviderChoice;

    public sealed record AnthropicChoice(string? Model, string? ShortModel) : AIProviderChoice;

    public sealed record OpenAIChoice(string? Model, string? ShortModel) : AIProviderChoice;

    public sealed record OpenAICompatibleChoice(string BaseUrl, string Model) : AIProviderChoice;

    public sealed record ClaudeCliChoice(string? Model, string? ShortModel) : AIProviderChoice;

    public sealed record CodexCliChoice(string? Model) : AIProviderChoice;
}

/// <summary>How the command-line agents run (Settings, AI, Speed and Effort). Other providers ignore it.</summary>
public sealed record AIAgentOptions(bool Fast = false, Effort? Effort = null);

/// <summary>Builds the provider of a choice. It returns null, never a half-configured provider, when the user chose none or the key is missing.</summary>
public static class AIProviderFactory
{
    public const string AnthropicId = "anthropic";
    public const string OpenAIId = "openai";
    public const string OpenAICompatibleId = "openai-compatible";

    public static async Task<IAIProvider?> MakeAsync(
        AIProviderChoice choice,
        IApiKeyStore keys,
        AgentSearch search,
        HttpClient http,
        AIAgentOptions? agent = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(choice);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(http);
        agent ??= new AIAgentOptions();
        switch (choice)
        {
            case AIProviderChoice.AnthropicChoice anthropic:
                return keys.Load(AnthropicId) is { } anthropicKey ? Anthropic(anthropic, anthropicKey, http) : null;
            case AIProviderChoice.OpenAIChoice openAI:
                return keys.Load(OpenAIId) is { } openAIKey ? OpenAI(openAI, openAIKey, http) : null;
            case AIProviderChoice.OpenAICompatibleChoice compatible:
                return OpenAIProvider.Compatible(compatible.BaseUrl, compatible.Model, http, keys.Load(OpenAICompatibleId));
            case AIProviderChoice.ClaudeCliChoice claude:
                if (await ClaudeAgentProvider.LocateAsync(search, cancellationToken) is not { } claudeProvider)
                {
                    return null;
                }

                if (claude.Model is { } claudeModel)
                {
                    claudeProvider = claudeProvider.WithModel(claudeModel);
                }

                if (claude.ShortModel is { } claudeShort)
                {
                    claudeProvider = claudeProvider.WithShortModel(claudeShort);
                }

                return claudeProvider.WithDefaultEffort(agent.Effort);
            case AIProviderChoice.CodexCliChoice codex:
                if (await CodexAgentProvider.LocateAsync(search, cancellationToken) is not { } codexProvider)
                {
                    return null;
                }

                if (codex.Model is { } codexModel)
                {
                    codexProvider = codexProvider.WithModel(codexModel);
                }

                return codexProvider.WithFast(agent.Fast).WithDefaultEffort(agent.Effort);
            default:
                return null;
        }
    }

    private static AnthropicProvider Anthropic(AIProviderChoice.AnthropicChoice choice, ApiKey key, HttpClient http)
    {
        var provider = new AnthropicProvider(key, http);
        if (choice.Model is { } model)
        {
            provider = provider.WithModel(model);
        }

        return choice.ShortModel is { } shortModel ? provider.WithShortModel(shortModel) : provider;
    }

    private static OpenAIProvider OpenAI(AIProviderChoice.OpenAIChoice choice, ApiKey key, HttpClient http)
    {
        var provider = OpenAIProvider.OpenAI(key, http);
        if (choice.Model is { } model)
        {
            provider = provider.WithModel(model);
        }

        return choice.ShortModel is { } shortModel ? provider.WithShortModel(shortModel) : provider;
    }
}
