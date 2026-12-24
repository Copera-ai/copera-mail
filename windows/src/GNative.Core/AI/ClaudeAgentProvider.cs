namespace GNative.Core.AI;

/// <summary>
/// Claude agent: the user's <c>claude</c> CLI in non-interactive mode (<c>-p</c>, <c>stream-json</c>), without tools. Uses the user's
/// subscription, no key.
/// </summary>
public sealed class ClaudeAgentProvider : IAIProvider
{
    internal const string Cli = "claude";

    private readonly string _program;
    private string _model = AnthropicProvider.DefaultModel;
    private string _shortModel = AnthropicProvider.DefaultShortModel;
    private Effort? _defaultEffort;
    private TimeSpan _idleTimeout = CliRunner.DefaultIdleTimeout;
    private TimeSpan _totalTimeout = CliRunner.DefaultTotalTimeout;
    private Func<CancellationToken, Task<IReadOnlyList<string>>> _searchDirs = AgentProviders.DefaultSearchDirs;
    private IReadOnlyDictionary<string, string>? _baseEnvironment;

    /// <param name="program">The CLI executable (or <c>.cmd</c> shim on Windows).</param>
    public ClaudeAgentProvider(string program)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(program);
        _program = program;
    }

    /// <summary>Looks for <c>claude</c> (manual path, <c>PATH</c>, login shell, usual folders); null when it is not there.</summary>
    public static async Task<ClaudeAgentProvider?> LocateAsync(AgentSearch search, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(search);
        try
        {
            var program = await search.ResolveAgentAsync(AgentKind.Claude, cancellationToken);
            return new ClaudeAgentProvider(program) { _searchDirs = search.DefaultSearchDirsAsync };
        }
        catch (AIException)
        {
            return null;
        }
    }

    public ClaudeAgentProvider WithModel(string model)
    {
        var copy = Copy();
        copy._model = model;
        return copy;
    }

    public ClaudeAgentProvider WithShortModel(string model)
    {
        var copy = Copy();
        copy._shortModel = model;
        return copy;
    }

    /// <summary>The effort for requests that do not set one (only passed when the model supports it).</summary>
    public ClaudeAgentProvider WithDefaultEffort(Effort? effort)
    {
        var copy = Copy();
        copy._defaultEffort = effort;
        return copy;
    }

    public ClaudeAgentProvider WithTimeouts(TimeSpan idle, TimeSpan total)
    {
        var copy = Copy();
        copy._idleTimeout = idle;
        copy._totalTimeout = total;
        return copy;
    }

    /// <summary>The folders for the child's <c>PATH</c> (tests pass fixed ones to skip the login shell).</summary>
    public ClaudeAgentProvider WithSearchDirs(IReadOnlyList<string> dirs)
    {
        var copy = Copy();
        copy._searchDirs = _ => Task.FromResult(dirs);
        return copy;
    }

    internal ClaudeAgentProvider WithBaseEnvironment(IReadOnlyDictionary<string, string> environment)
    {
        var copy = Copy();
        copy._baseEnvironment = environment;
        return copy;
    }

    private ClaudeAgentProvider Copy() => (ClaudeAgentProvider)MemberwiseClone();

    private string ModelFor(AIRequest request) => request.Task.IsShort() ? _shortModel : _model;

    /// <summary>How the CLI is run for this request. The prompt is in <see cref="CliSpec.Stdin"/>, never in the arguments.</summary>
    internal CliSpec BuildSpec(AIRequest request)
    {
        var model = ModelFor(request);

        // --safe-mode turns off CLAUDE.md, hooks, MCP, skills and plugins; --tools "" removes every tool (nothing from disk); the cwd
        // is an empty temporary directory. No --bare: it ignores the subscription login.
        var arguments = new List<string>
        {
            "-p", "--output-format", "stream-json", "--verbose", "--include-partial-messages", "--safe-mode", "--tools", string.Empty,
            "--strict-mcp-config", "--disable-slash-commands", "--no-session-persistence", "--permission-mode", "dontAsk",
            "--model", model, "--system-prompt", request.System,
        };

        // claude --help: --effort <low|medium|high|xhigh|max>. There is no fast mode flag.
        if ((request.Effort ?? _defaultEffort) is { } effort && ModelCapabilities.For(ProviderKind.ClaudeCli, model).SupportsEffort(effort))
        {
            arguments.AddRange(["--effort", effort.RawValue()]);
        }

        return new CliSpec(
            Cli,
            _program,
            arguments,
            CliRunner.Transcript(request),
            ["ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN"],
            _ => [],
            _searchDirs,
            _idleTimeout,
            _totalTimeout,
            _baseEnvironment);
    }

    public IAsyncEnumerable<AIChunk> Stream(AIRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CliRunner.Stream(BuildSpec(request), new ClaudeLineParser(), cancellationToken);
    }

    public Task<string> TestAsync(CancellationToken cancellationToken = default)
    {
        var probe = AIProbe.Request();
        return AIProbe.RunAsync(Stream(probe, cancellationToken), ModelFor(probe), cancellationToken);
    }
}

internal sealed class ClaudeLineParser : ICliLineParser
{
    private bool _sawPartial;
    private bool _emittedText;

    public IReadOnlyList<AIChunk> Parse(string line)
    {
        var trimmed = line.Trim();

        // Lines that are not JSON (warnings) are ignored.
        if (trimmed.Length == 0 || JsonNav.ParseObject(trimmed) is not { } json)
        {
            return [];
        }

        var type = json.String("type");
        if (type == "system" && json.String("subtype") == "init")
        {
            return json.String("model") is { } model ? [AIChunk.Model(model)] : [];
        }

        if (type == "stream_event")
        {
            var sseEvent = json.Object("event");
            var delta = sseEvent?.Object("delta");
            if (sseEvent?.String("type") != "content_block_delta" || delta?.String("type") != "text_delta")
            {
                return [];
            }

            _sawPartial = true;
            if (delta.String("text") is not { Length: > 0 } text)
            {
                return [];
            }

            _emittedText = true;
            return [AIChunk.Text(text)];
        }

        if (type == "assistant" && !_sawPartial)
        {
            // Without partial messages the text comes whole in the assistant event.
            var blocks = (json.Object("message")?.Array("content") ?? []).OfType<System.Text.Json.Nodes.JsonObject>();
            var text = string.Concat(blocks.Where(block => block.String("type") == "text").Select(block => block.String("text")));
            if (text.Length == 0)
            {
                return [];
            }

            _emittedText = true;
            return [AIChunk.Text(text)];
        }

        if (type == "result")
        {
            if (json.Bool("is_error") == true)
            {
                throw new AIException(MapResultError(json.String("result") ?? string.Empty));
            }

            var chunks = new List<AIChunk>();
            if (!_emittedText && json.String("result") is { Length: > 0 } result)
            {
                chunks.Add(AIChunk.Text(result));
            }

            chunks.Add(AIChunk.Done);
            return chunks;
        }

        return [];
    }

    private static readonly string[] NotSignedInWords = ["login", "log in", "authenticat", "401"];
    private static readonly string[] RateLimitWords = ["rate limit", "usage limit", "429"];

    internal static AIError MapResultError(string message)
    {
        var lower = message.ToLowerInvariant();
        if (NotSignedInWords.Any(word => lower.Contains(word, StringComparison.Ordinal)))
        {
            return AIError.NotSignedIn(ClaudeAgentProvider.Cli);
        }

        if (RateLimitWords.Any(word => lower.Contains(word, StringComparison.Ordinal)))
        {
            return AIError.RateLimited();
        }

        return AIError.CliFailed(ClaudeAgentProvider.Cli, null);
    }
}

/// <summary>What the two CLI providers share.</summary>
internal static class AgentProviders
{
    /// <summary>Without an <see cref="AgentSearch"/>: the process <c>PATH</c> and the usual folders (no login shell).</summary>
    public static Task<IReadOnlyList<string>> DefaultSearchDirs(CancellationToken cancellationToken)
    {
        var environment = ProcessSupport.CurrentEnvironment();
        var process = (environment.GetValueOrDefault("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return Task.FromResult(AgentDiscovery.MergeDirs(process, [], ProcessSupport.HomeOf(environment), environment));
    }
}
