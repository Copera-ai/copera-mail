namespace GNative.Core.AI;

/// <summary>
/// Codex agent: the user's <c>codex</c> CLI in non-interactive <c>exec</c> (<c>--json</c>), read-only sandbox. Uses the user's account, no key.
/// </summary>
public sealed class CodexAgentProvider : IAIProvider
{
    internal const string Cli = "codex";

    private readonly string _program;
    private string? _model;
    private bool _fast;
    private Effort? _defaultEffort;
    private TimeSpan _idleTimeout = CliRunner.DefaultIdleTimeout;
    private TimeSpan _totalTimeout = CliRunner.DefaultTotalTimeout;
    private Func<CancellationToken, Task<IReadOnlyList<string>>> _searchDirs = AgentProviders.DefaultSearchDirs;
    private IReadOnlyDictionary<string, string>? _baseEnvironment;

    /// <param name="program">The CLI executable (or <c>.cmd</c> shim on Windows).</param>
    public CodexAgentProvider(string program)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(program);
        _program = program;
    }

    /// <summary>Looks for <c>codex</c> (manual path, <c>PATH</c>, login shell, usual folders); null when it is not there.</summary>
    public static async Task<CodexAgentProvider?> LocateAsync(AgentSearch search, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(search);
        try
        {
            var program = await search.ResolveAgentAsync(AgentKind.Codex, cancellationToken);
            return new CodexAgentProvider(program) { _searchDirs = search.DefaultSearchDirsAsync };
        }
        catch (AIException)
        {
            return null;
        }
    }

    /// <summary>Pins the model; without it Codex's own default applies.</summary>
    public CodexAgentProvider WithModel(string model)
    {
        var copy = Copy();
        copy._model = model;
        return copy;
    }

    /// <summary>Fast service tier (<c>-c service_tier="fast"</c>). <c>--ignore-user-config</c> drops the user's own tier, so it is passed here.</summary>
    public CodexAgentProvider WithFast(bool fast)
    {
        var copy = Copy();
        copy._fast = fast;
        return copy;
    }

    /// <summary>The effort for requests that do not set one.</summary>
    public CodexAgentProvider WithDefaultEffort(Effort? effort)
    {
        var copy = Copy();
        copy._defaultEffort = effort;
        return copy;
    }

    public CodexAgentProvider WithTimeouts(TimeSpan idle, TimeSpan total)
    {
        var copy = Copy();
        copy._idleTimeout = idle;
        copy._totalTimeout = total;
        return copy;
    }

    /// <summary>The folders for the child's <c>PATH</c> (tests pass fixed ones to skip the login shell).</summary>
    public CodexAgentProvider WithSearchDirs(IReadOnlyList<string> dirs)
    {
        var copy = Copy();
        copy._searchDirs = _ => Task.FromResult(dirs);
        return copy;
    }

    internal CodexAgentProvider WithBaseEnvironment(IReadOnlyDictionary<string, string> environment)
    {
        var copy = Copy();
        copy._baseEnvironment = environment;
        return copy;
    }

    private CodexAgentProvider Copy() => (CodexAgentProvider)MemberwiseClone();

    private static readonly string[] DisabledFeatures =
        ["shell_tool", "unified_exec", "apps", "plugins", "multi_agent", "browser_use", "computer_use", "image_generation"];

    /// <summary>How the CLI is run for this request. The prompt is in <see cref="CliSpec.Stdin"/>, never in the arguments.</summary>
    internal CliSpec BuildSpec(AIRequest request)
    {
        // No tools: exec has no option that turns them all off, so the read-only sandbox, the empty temporary directory (-C and
        // cwd), the never approval, the user's config ignored (no MCP or plugins of theirs) and the shell, plugin and browser
        // features turned off are combined.
        var arguments = new List<string>
        {
            "exec", "--json", "--ephemeral", "--skip-git-repo-check", "--ignore-user-config", "--ignore-rules", "--sandbox", "read-only",
            "-c", "approval_policy=\"never\"", "-c", "web_search=\"disabled\"",
        };
        foreach (var feature in DisabledFeatures)
        {
            arguments.AddRange(["--disable", feature]);
        }

        if (_model is { } model)
        {
            arguments.AddRange(["--model", model]);
        }

        // codex exec -c model_reasoning_effort=... (no own flag, and no fast mode in --help).
        if ((request.Effort ?? _defaultEffort) is { } effort)
        {
            arguments.AddRange(["-c", $"model_reasoning_effort=\"{effort.RawValue()}\""]);
        }

        // service_tier is a config key; the CLI has no flag for it. Both fast on the request and the provider turn it on.
        if (_fast || request.Fast)
        {
            arguments.AddRange(["-c", "service_tier=\"fast\""]);
        }

        // exec has no system prompt: the instructions go at the start of stdin (- = read from it).
        var stdin = $"<instructions>\n{request.System}\n</instructions>\n\n{CliRunner.Transcript(request)}";
        return new CliSpec(
            Cli,
            _program,
            arguments,
            stdin,
            ["OPENAI_API_KEY", "CODEX_API_KEY"],
            directory => ["-C", directory, "-"],
            _searchDirs,
            _idleTimeout,
            _totalTimeout,
            _baseEnvironment);
    }

    public IAsyncEnumerable<AIChunk> Stream(AIRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CliRunner.Stream(BuildSpec(request), new CodexLineParser(_model), cancellationToken);
    }

    public Task<string> TestAsync(CancellationToken cancellationToken = default) =>
        AIProbe.RunAsync(Stream(AIProbe.Request(), cancellationToken), _model ?? "codex (default model)", cancellationToken);
}

internal sealed class CodexLineParser(string? model) : ICliLineParser
{
    private static readonly string[] NotSignedInWords = ["login", "log in", "auth", "401"];
    private static readonly string[] RateLimitWords = ["rate limit", "usage limit"];

    private string? _model = model;

    public IReadOnlyList<AIChunk> Parse(string line)
    {
        if (JsonNav.ParseObject(line.Trim()) is not { } json)
        {
            return [];
        }

        var chunks = new List<AIChunk>();
        if (_model is { } pinned)
        {
            chunks.Add(AIChunk.Model(pinned));
            _model = null;
        }

        switch (json.String("type"))
        {
            // Codex does not stream the text: the message arrives whole.
            case "item.completed":
                var item = json.Object("item");
                if (item?.String("type") == "agent_message" && item.String("text") is { Length: > 0 } text)
                {
                    chunks.Add(AIChunk.Text(text));
                }

                break;
            case "turn.completed":
                chunks.Add(AIChunk.Done);
                break;
            case "turn.failed":
            case "error":
                var message = (json.Object("error")?.String("message") ?? json.String("message") ?? string.Empty).ToLowerInvariant();
                if (NotSignedInWords.Any(word => message.Contains(word, StringComparison.Ordinal)))
                {
                    throw new AIException(AIError.NotSignedIn(CodexAgentProvider.Cli));
                }

                if (RateLimitWords.Any(word => message.Contains(word, StringComparison.Ordinal)))
                {
                    throw new AIException(AIError.RateLimited());
                }

                throw new AIException(AIError.CliFailed(CodexAgentProvider.Cli, null));
            default:
                break;
        }

        return chunks;
    }
}
