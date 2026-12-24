using GNative.Core.AI;
using static GNative.Core.Tests.AI.AITestHelpers;

namespace GNative.Core.Tests.AI;

// Port of Tests/GNAITests/CLIAgentTests.swift (Claude agent, Codex agent, agent speed and effort, local agent detection).
// Fake CLIs are /bin/sh scripts, so the process tests run on macOS and Linux; the same behavior is covered on Windows by WindowsCliTests.
internal static class CliFixtures
{
    public const string ClaudeOk = """
        printf '%s\n' "$@" > "$OUT/args"
        cat > "$OUT/stdin"
        pwd > "$OUT/cwd"
        ls -A | wc -l > "$OUT/cwd_entries"
        env | grep -c '^ANTHROPIC_API_KEY=' > "$OUT/key_env"
        echo 'not json, ignored'
        echo '{"type":"system","subtype":"init","model":"claude-sonnet-5-5"}'
        echo '{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"Hel"}}}'
        echo '{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"lo"}}}'
        echo '{"type":"assistant","message":{"content":[{"type":"text","text":"Hello"}]}}'
        echo '{"type":"result","subtype":"success","is_error":false,"result":"Hello"}'
        """;

    public static ClaudeAgentProvider Claude(string program) => new ClaudeAgentProvider(program).WithSearchDirs([]);

    public static CodexAgentProvider Codex(string program) => new CodexAgentProvider(program).WithSearchDirs([]);

    public static string[] Lines(string text) => text.Split('\n');
}

[Collection("AI CLI processes")]
public sealed class ClaudeAgentTests
{
    [PosixFact]
    public async Task RunsWithoutToolsAndStreams()
    {
        using var dir = new TempDirectory();
        var output = dir.File("out");
        Directory.CreateDirectory(output);
        var program = dir.Script("claude", $"OUT={output}\n{CliFixtures.ClaudeOk}");

        // The key that would swap the subscription for billing is set in the environment the child starts from, and must not reach it.
        var environment = ProcessEnvironment.With(("ANTHROPIC_API_KEY", "sk-not-real"), ("ANTHROPIC_AUTH_TOKEN", "tok-not-real"));
        var agent = CliFixtures.Claude(program).WithBaseEnvironment(environment);
        var got = await CollectAsync(agent.Stream(CliRequest()));
        Assert.Equal<AIChunk>([AIChunk.Model("claude-sonnet-5-5"), AIChunk.Text("Hel"), AIChunk.Text("lo"), AIChunk.Done], got);

        var args = CliFixtures.Lines(dir.Read("out/args"));
        foreach (var flag in new[] { "-p", "--safe-mode", "--strict-mcp-config", "--no-session-persistence", "--disable-slash-commands" })
        {
            Assert.True(args.Contains(flag), $"missing {flag}: {string.Join(' ', args)}");
        }

        string? ValueAfter(string flag)
        {
            var at = Array.IndexOf(args, flag);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        }

        Assert.Equal("stream-json", ValueAfter("--output-format"));
        Assert.Equal(string.Empty, ValueAfter("--tools"));
        Assert.Equal("claude-sonnet-5-5", ValueAfter("--model"));
        Assert.Equal("SYS PROMPT", ValueAfter("--system-prompt"));

        // The e-mail content goes through stdin, never argv.
        Assert.DoesNotContain(args, arg => arg.Contains("PRIVATE", StringComparison.Ordinal));
        Assert.Equal("PRIVATE BODY", dir.Read("out/stdin"));
        Assert.Equal("0", dir.Read("out/cwd_entries").Trim());
        Assert.Equal("0", dir.Read("out/key_env").Trim());
    }

    [PosixFact]
    public async Task FallsBackToTheAssistantEventWithoutPartials()
    {
        using var dir = new TempDirectory();
        var program = dir.Script("claude", """
            cat > /dev/null
            echo '{"type":"assistant","message":{"content":[{"type":"text","text":"Whole"}]}}'
            echo '{"type":"result","is_error":false,"result":"Whole"}'
            """);
        Assert.Equal("Whole", await AIStreams.CollectTextAsync(CliFixtures.Claude(program).Stream(CliRequest())));
    }

    [PosixFact]
    public async Task NotSignedInAndExitFailure()
    {
        using var dir = new TempDirectory();
        var unauthenticated = dir.Script("claude-unauth", "cat > /dev/null\necho '{\"type\":\"result\",\"is_error\":true,\"result\":\"Not logged in · Please run /login\"}'");
        Assert.Equal(AIError.NotSignedIn("claude"), await StreamErrorAsync(CliFixtures.Claude(unauthenticated).Stream(CliRequest())));

        var crash = dir.Script("claude-crash", "cat > /dev/null\nexit 3");
        Assert.Equal(AIError.CliFailed("claude", 3), await StreamErrorAsync(CliFixtures.Claude(crash).Stream(CliRequest())));

        var missing = dir.File("missing");
        Assert.Equal(AIError.CliNotFound("claude", missing), await StreamErrorAsync(CliFixtures.Claude(missing).Stream(CliRequest())));
    }

    [PosixFact]
    public async Task TimeoutKillsTheChild()
    {
        using var dir = new TempDirectory();
        var pidFile = dir.File("pid");

        // Sleeps far longer than the deadline: only the provider's kill ends it.
        var program = dir.Script("claude", $"echo $$ > {pidFile}\nexec sleep 600");
        var slow = CliFixtures.Claude(program).WithTimeouts(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(60));
        Assert.Equal(AIError.Timeout, await StreamErrorAsync(slow.Stream(CliRequest())));
        Assert.True(await ProcessGoneAsync(pidFile));
    }

    [PosixFact]
    public async Task TheTotalDeadlineAlsoEndsAChattyChild()
    {
        using var dir = new TempDirectory();
        var pidFile = dir.File("pid");
        var line = """{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"."}}}""";
        var program = dir.Script("claude", $"echo $$ > {pidFile}\nwhile true; do echo '{line}'; sleep 0.1; done");
        var agent = CliFixtures.Claude(program).WithTimeouts(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1));
        Assert.Equal(AIError.Timeout, await StreamErrorAsync(agent.Stream(CliRequest())));
        Assert.True(await ProcessGoneAsync(pidFile));
    }

    [PosixFact]
    public async Task DroppingTheStreamKillsTheChild()
    {
        using var dir = new TempDirectory();
        var pidFile = dir.File("pid");
        var line = """{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"a"}}}""";
        var program = dir.Script("claude", $"echo $$ > {pidFile}\necho '{line}'\nexec sleep 30");
        AIChunk? first = null;
        await foreach (var chunk in CliFixtures.Claude(program).Stream(CliRequest()))
        {
            first = chunk;
            break;
        }

        Assert.Equal(AIChunk.Text("a"), first);
        Assert.True(await ProcessGoneAsync(pidFile));
    }

    [PosixFact]
    public async Task CancellingTheTokenKillsTheChild()
    {
        using var dir = new TempDirectory();
        var pidFile = dir.File("pid");
        var program = dir.Script("claude", $"echo $$ > {pidFile}\nexec sleep 30");
        using var cts = new CancellationTokenSource();
        var run = async () => await AIStreams.CollectTextAsync(CliFixtures.Claude(program).Stream(CliRequest(), cts.Token), cts.Token);
        var task = run();
        Assert.True(await EventuallyAsync(() => File.Exists(pidFile) && File.ReadAllText(pidFile).Trim().Length > 0, 10));
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.True(await ProcessGoneAsync(pidFile));
    }

    [PosixFact]
    public async Task SpawnFailureNamesThePath()
    {
        using var dir = new TempDirectory();
        var program = dir.BrokenScript("claude");
        var error = await StreamErrorAsync(CliFixtures.Claude(program).Stream(CliRequest()));
        Assert.Equal(AIErrorKind.CliSpawnFailed, error.Kind);
        Assert.Equal("claude", error.Cli);
        Assert.Equal(program, error.ProgramPath);
        Assert.Contains(program, error.Description, StringComparison.Ordinal);
    }

    [PosixFact]
    public async Task TestConnectionReportsTheModel()
    {
        using var dir = new TempDirectory();

        // The redirects to /dev/null/x fail without stopping the script; what matters is the JSON output.
        var program = dir.Script("claude", CliFixtures.ClaudeOk.Replace("$OUT", "/dev/null/x", StringComparison.Ordinal));
        Assert.Equal("claude-sonnet-5-5", await CliFixtures.Claude(program).TestAsync());
    }

    [PosixFact]
    public async Task PassesEffortOnlyWhenSupported()
    {
        using var dir = new TempDirectory();
        var program = dir.Script("claude", $$"""
            printf '%s\n' "$@" > "{{dir.Path}}/args"
            cat > /dev/null
            echo '{"type":"result","is_error":false,"result":"ok"}'
            """);
        string[] Args() => CliFixtures.Lines(dir.Read("args"));
        var opus = CliFixtures.Claude(program).WithModel("claude-opus-5-5");
        await AIStreams.CollectTextAsync(opus.Stream(CliRequest(Effort.Max)));
        var sent = Args();
        var at = Array.IndexOf(sent, "--effort");
        Assert.True(at >= 0);
        Assert.Equal("max", sent[at + 1]);

        // Fast mode has no flag in the CLI: it never goes.
        await AIStreams.CollectTextAsync(opus.Stream(CliRequest(fast: true)));
        Assert.DoesNotContain(Args(), arg => arg == "--effort" || arg.Contains("fast", StringComparison.Ordinal));

        // Haiku 4.5 takes no effort.
        await AIStreams.CollectTextAsync(CliFixtures.Claude(program).WithModel("claude-haiku-4-5").Stream(CliRequest(Effort.High)));
        Assert.DoesNotContain("--effort", Args());
    }
}

[Collection("AI CLI processes")]
public sealed class CodexAgentTests
{
    [PosixFact]
    public async Task RunsReadOnlyInAnEmptyDirectory()
    {
        using var dir = new TempDirectory();
        var output = dir.File("out");
        Directory.CreateDirectory(output);
        var program = dir.Script("codex", $$$"""
            OUT={{{output}}}
            printf '%s\n' "$@" > "$OUT/args"
            cat > "$OUT/stdin"
            ls -A | wc -l > "$OUT/cwd_entries"
            echo '{"type":"thread.started","thread_id":"t"}'
            echo '{"type":"item.completed","item":{"id":"i0","type":"reasoning","text":"thinking"}}'
            printf '%s\n' '{"type":"item.completed","item":{"id":"i1","type":"agent_message","text":"SUBJECT: Hi\n\nBody"}}'
            echo '{"type":"turn.completed","usage":{}}'
            """);
        var agent = CliFixtures.Codex(program).WithModel("gpt-5-codex");
        var got = await CollectAsync(agent.Stream(CliRequest()));
        Assert.Equal<AIChunk>([AIChunk.Model("gpt-5-codex"), AIChunk.Text("SUBJECT: Hi\n\nBody"), AIChunk.Done], got);

        var args = CliFixtures.Lines(dir.Read("out/args")).SkipLast(1).ToArray();
        Assert.Equal("exec", args[0]);
        foreach (var flag in new[] { "--json", "--ephemeral", "--ignore-user-config" })
        {
            Assert.True(args.Contains(flag), flag);
        }

        string? ValueAfter(string flag)
        {
            var at = Array.IndexOf(args, flag);
            return at >= 0 ? args[at + 1] : null;
        }

        Assert.Equal("read-only", ValueAfter("--sandbox"));
        Assert.Equal("gpt-5-codex", ValueAfter("--model"));
        Assert.Equal("-", args[^1]);
        Assert.Contains(args.Zip(args.Skip(1)), pair => pair is { First: "--disable", Second: "shell_tool" });
        Assert.DoesNotContain(args, arg => arg.Contains("PRIVATE", StringComparison.Ordinal));
        var stdin = dir.Read("out/stdin");
        Assert.Contains("SYS PROMPT", stdin, StringComparison.Ordinal);
        Assert.Contains("PRIVATE BODY", stdin, StringComparison.Ordinal);
        Assert.Equal("0", dir.Read("out/cwd_entries").Trim());
    }

    [PosixFact]
    public async Task Failures()
    {
        using var dir = new TempDirectory();
        var unauthenticated = dir.Script("codex-unauth", "cat > /dev/null\necho '{\"type\":\"error\",\"message\":\"401 Unauthorized: please log in\"}'");
        Assert.Equal(AIError.NotSignedIn("codex"), await StreamErrorAsync(CliFixtures.Codex(unauthenticated).Stream(CliRequest())));
        var failed = dir.Script("codex-failed", "cat > /dev/null\necho '{\"type\":\"turn.failed\",\"error\":{\"message\":\"boom\"}}'");
        Assert.Equal(AIError.CliFailed("codex", null), await StreamErrorAsync(CliFixtures.Codex(failed).Stream(CliRequest())));
    }

    [PosixFact]
    public async Task PassesEffortAsConfig()
    {
        using var dir = new TempDirectory();
        var program = dir.Script("codex", $$"""
            printf '%s\n' "$@" > "{{dir.Path}}/args"
            cat > /dev/null
            echo '{"type":"turn.completed"}'
            """);
        var agent = CliFixtures.Codex(program);
        await AIStreams.CollectTextAsync(agent.Stream(CliRequest(Effort.High)));
        Assert.Contains("model_reasoning_effort=\"high\"", CliFixtures.Lines(dir.Read("args")));
        await AIStreams.CollectTextAsync(agent.Stream(CliRequest()));
        Assert.DoesNotContain("reasoning_effort", dir.Read("args"), StringComparison.Ordinal);
    }
}

// The arguments are built before the process starts, so they are checked on every system without running anything.
public sealed class AgentArgumentTests
{
    [Fact]
    public void CodexFastAddsTheServiceTier()
    {
        var fast = CliFixtures.Codex("codex").WithFast(true).BuildSpec(CliRequest()).Arguments;
        Assert.Contains(fast.Zip(fast.Skip(1)), pair => pair is { First: "-c", Second: "service_tier=\"fast\"" });
        Assert.DoesNotContain(CliFixtures.Codex("codex").WithFast(false).BuildSpec(CliRequest()).Arguments, arg => arg.Contains("service_tier", StringComparison.Ordinal));
        Assert.Contains("service_tier=\"fast\"", CliFixtures.Codex("codex").BuildSpec(CliRequest(fast: true)).Arguments);
    }

    [Fact]
    public void CodexDefaultEffortAppliesUnlessTheRequestSetsOne()
    {
        var agent = CliFixtures.Codex("codex").WithDefaultEffort(Effort.XHigh);
        Assert.Contains("model_reasoning_effort=\"xhigh\"", agent.BuildSpec(CliRequest()).Arguments);
        var overridden = agent.BuildSpec(CliRequest(Effort.Low)).Arguments;
        Assert.Contains("model_reasoning_effort=\"low\"", overridden);
        Assert.DoesNotContain("model_reasoning_effort=\"xhigh\"", overridden);
    }

    [Fact]
    public void ClaudeDefaultEffortIsPassedAsTheFlag()
    {
        var list = CliFixtures.Claude("claude").WithDefaultEffort(Effort.High).BuildSpec(CliRequest()).Arguments;
        Assert.Contains(list.Zip(list.Skip(1)), pair => pair is { First: "--effort", Second: "high" });
        Assert.DoesNotContain("--effort", CliFixtures.Claude("claude").BuildSpec(CliRequest()).Arguments);
    }

    [Fact]
    public void ThePromptNeverGoesInTheArgumentsOfEitherAgent()
    {
        foreach (var spec in new[] { CliFixtures.Claude("claude").BuildSpec(CliRequest()), CliFixtures.Codex("codex").BuildSpec(CliRequest()) })
        {
            Assert.DoesNotContain(spec.Arguments, arg => arg.Contains("PRIVATE", StringComparison.Ordinal));
            Assert.Contains("PRIVATE BODY", spec.Stdin, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void KeysThatWouldSwapTheSubscriptionForBillingAreRemoved()
    {
        Assert.Equal(["ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN"], CliFixtures.Claude("claude").BuildSpec(CliRequest()).EnvironmentRemove);
        Assert.Equal(["OPENAI_API_KEY", "CODEX_API_KEY"], CliFixtures.Codex("codex").BuildSpec(CliRequest()).EnvironmentRemove);
    }

    [Fact]
    public void TheTranscriptJoinsSeveralMessagesAndLeavesOneAlone()
    {
        var one = new AIRequest(AITask.Draft, "s", [AIMessage.User("only")], 1);
        Assert.Equal("only", CliRunner.Transcript(one));
        var several = new AIRequest(AITask.Draft, "s", [AIMessage.User("a"), AIMessage.Assistant("b")], 1);
        Assert.Equal("[user]\na\n\n[assistant]\nb", CliRunner.Transcript(several));
    }

    [Fact]
    public void TheClaudeParserIgnoresNoiseAndMapsResultErrors()
    {
        var parser = new ClaudeLineParser();
        Assert.Empty(parser.Parse("warning: something"));
        Assert.Empty(parser.Parse("   "));
        Assert.Equal(AIError.RateLimited(), ClaudeLineParser.MapResultError("Usage limit reached"));
        Assert.Equal(AIError.CliFailed("claude", null), ClaudeLineParser.MapResultError("kaboom"));
    }
}

/// <summary>Environment dictionaries for the child processes of the tests.</summary>
internal static class ProcessEnvironment
{
    public static IReadOnlyDictionary<string, string> With(params (string Name, string Value)[] extra)
    {
        var environment = new Dictionary<string, string>(ProcessSupport.CurrentEnvironment());
        foreach (var (name, value) in extra)
        {
            environment[name] = value;
        }

        return environment;
    }
}

[Collection("AI CLI processes")]
public sealed class LocalAgentTests
{
    private const string ClaudeSignedIn = """
        case "$1" in
          --version) echo "2.1.300 (Claude Code)";;
          auth) echo '{"loggedIn": true, "email": "someone@example.com"}';;
        esac
        """;

    [PosixFact]
    public async Task ReadsVersionAndLoginState()
    {
        using var dir = new TempDirectory();
        dir.Script("claude", ClaudeSignedIn);
        dir.Script("codex", """
            case "$1" in
              --version) echo "codex-cli 0.156.1";;
              login) echo "Not logged in" >&2; exit 1;;
            esac
            """);
        var agents = await LocalAgents.DetectAsync([dir.Path]);
        Assert.Equal(2, agents.Count);
        Assert.True(agents[0].Kind == AgentKind.Claude && agents[0].Version == "2.1.300" && agents[0].SignedIn);
        Assert.True(agents[1].Kind == AgentKind.Codex && agents[1].Version == "0.156.1" && !agents[1].SignedIn);
        Assert.DoesNotContain("someone@example.com", string.Join(' ', agents), StringComparison.Ordinal);
        using var empty = new TempDirectory();
        Assert.Empty(await LocalAgents.DetectAsync([empty.Path]));
    }

    [PosixFact]
    public async Task InspectionExplainsEachFailureWithThePath()
    {
        using var dir = new TempDirectory();

        // Not signed in.
        var claudePath = dir.Script("claude", """
            case "$1" in
              --version) echo "2.1.300 (Claude Code)";;
              auth) echo '{"loggedIn": false}';;
            esac
            """);

        // Does not run: the shebang's interpreter does not exist.
        using var broken = new TempDirectory();
        var codexPath = broken.BrokenScript("codex");

        var reports = await LocalAgents.InspectAsync([dir.Path, broken.Path], [null, null]);
        Assert.Equal(AgentState.NotSignedIn, reports[0].State);
        Assert.Equal(claudePath, reports[0].Path);
        Assert.Contains(claudePath, reports[0].Describe(), StringComparison.Ordinal);
        Assert.IsType<AgentState.FailedToRunState>(reports[1].State);
        Assert.Contains(codexPath, reports[1].Describe(), StringComparison.Ordinal);

        // Nothing in the folders: "not found"; a bad manual path: the path shows up.
        using var empty = new TempDirectory();
        var gone = empty.File("moved/claude");
        var missing = await LocalAgents.InspectAsync([empty.Path], [gone, null]);
        Assert.Equal(AgentState.ManualPathInvalid, missing[0].State);
        Assert.Contains(gone, missing[0].Describe(), StringComparison.Ordinal);
        Assert.Equal(AgentState.NotFound, missing[1].State);
        Assert.Null(missing[1].Path);
    }

    [PosixFact]
    public async Task AManualPathBeatsTheSearchFolders()
    {
        using var search = new TempDirectory();
        using var manual = new TempDirectory();
        search.Script("claude", "exit 1");
        var chosen = manual.Script("claude", """
            case "$1" in
              --version) echo "9.9.9 (Claude Code)";;
              auth) echo '{"loggedIn": true}';;
            esac
            """);
        var reports = await LocalAgents.InspectAsync([search.Path], [chosen, null]);
        Assert.Equal(AgentState.Ready, reports[0].State);
        Assert.Equal(chosen, reports[0].Path);
        Assert.True(reports[0].IsReady);
    }
}
