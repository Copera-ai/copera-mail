using System.Diagnostics;
using System.Text;
using GNative.Core.AI;
using static GNative.Core.Tests.AI.AITestHelpers;

namespace GNative.Core.Tests.AI;

// Windows only (skipped elsewhere): the CLI runner with real Windows children (PowerShell stands in for the CLI), the kill-on-close
// job object, and a .cmd shim that is resolved to a real .exe. The macOS side of the same behavior is in CliAgentTests.
[Collection("AI CLI processes")]
public sealed class WindowsCliTests
{
    private static string PowerShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    /// <summary>The arguments that run <paramref name="script"/> as a PowerShell command line without any quoting concerns.</summary>
    private static string[] Encoded(string script) =>
        ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))];

    private static CliSpec Spec(string script, string stdin = "", IReadOnlyList<string>? remove = null, IReadOnlyDictionary<string, string>? environment = null) =>
        new(
            "claude",
            PowerShell,
            Encoded(script),
            stdin,
            remove ?? [],
            _ => [],
            _ => Task.FromResult<IReadOnlyList<string>>([]),
            TimeSpan.FromSeconds(30),
            TimeSpan.FromSeconds(60),
            environment ?? ProcessEnvironment.With());

    private const string TextDelta = """{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"a"}}}""";

    [WindowsFact]
    public async Task RunsInAnEmptyDirectoryWithThePromptOnStdinAndTheKeyRemoved()
    {
        using var dir = new TempDirectory();
        var report = dir.File("report.txt");
        var script = $$"""
            $in = [Console]::In.ReadToEnd()
            $lines = @($in, (@(Get-ChildItem -Force).Count), $env:GN_FAKE_KEY, $PWD.Path)
            [IO.File]::WriteAllLines('{{report}}', $lines)
            [Console]::Out.WriteLine('{"type":"system","subtype":"init","model":"claude-sonnet-5-5"}')
            [Console]::Out.WriteLine('{{TextDelta}}')
            [Console]::Out.WriteLine('{"type":"result","is_error":false,"result":"a"}')
            """;
        var environment = ProcessEnvironment.With(("GN_FAKE_KEY", "not-a-real-key"));
        var spec = Spec(script, "PRIVATE BODY", ["GN_FAKE_KEY"], environment);
        var got = await CollectAsync(CliRunner.Stream(spec, new ClaudeLineParser(), CancellationToken.None));
        Assert.Equal<AIChunk>([AIChunk.Model("claude-sonnet-5-5"), AIChunk.Text("a"), AIChunk.Done], got);
        var lines = File.ReadAllLines(report);
        Assert.Equal("PRIVATE BODY", lines[0].Trim());
        Assert.Equal("0", lines[1].Trim());
        Assert.Equal(string.Empty, lines[2].Trim());
        Assert.StartsWith(Path.Combine(Path.GetTempPath(), "gn-ai-"), lines[3], StringComparison.OrdinalIgnoreCase);
    }

    [WindowsFact]
    public async Task ArgumentsReachTheChildIntactWhateverTheyContain()
    {
        using var dir = new TempDirectory();
        var script = dir.File("args.ps1");
        var report = dir.File("args.txt");
        File.WriteAllText(script, $"[IO.File]::WriteAllText('{report}', ($args -join [char]31))\r\n[Console]::Out.WriteLine('{{\"type\":\"result\",\"is_error\":false,\"result\":\"ok\"}}')\r\n");
        string[] hostile = ["he said \"hi\"", "a&b|c>d", "line1\nline2", "100% $env:PATH", "trailing\\"];
        var spec = new CliSpec(
            "claude",
            PowerShell,
            ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, .. hostile],
            string.Empty,
            [],
            _ => [],
            _ => Task.FromResult<IReadOnlyList<string>>([]),
            TimeSpan.FromSeconds(30),
            TimeSpan.FromSeconds(60));
        await CollectAsync(CliRunner.Stream(spec, new ClaudeLineParser(), CancellationToken.None));
        Assert.Equal(string.Join('\u001f', hostile), File.ReadAllText(report).Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [WindowsFact]
    public async Task LeavingTheStreamKillsTheChildAndWhatItStarted()
    {
        using var dir = new TempDirectory();
        var pids = dir.File("pids.txt");
        var script = $$"""
            $p = Start-Process -PassThru -NoNewWindow -FilePath ping.exe -ArgumentList '-n','120','127.0.0.1' -RedirectStandardOutput '{{dir.File("ping.out")}}'
            [IO.File]::WriteAllText('{{pids}}', "$PID $($p.Id)")
            [Console]::Out.WriteLine('{{TextDelta}}')
            Start-Sleep -Seconds 120
            """;
        AIChunk? first = null;
        await foreach (var chunk in CliRunner.Stream(Spec(script), new ClaudeLineParser(), CancellationToken.None))
        {
            first = chunk;
            break;
        }

        Assert.Equal(AIChunk.Text("a"), first);
        Assert.True(await EventuallyAsync(() => File.Exists(pids) && File.ReadAllText(pids).Contains(' ', StringComparison.Ordinal), 10));
        var ids = File.ReadAllText(pids).Split(' ').Select(int.Parse).ToArray();
        foreach (var id in ids)
        {
            Assert.True(await EventuallyAsync(() => !IsRunning(id), 10), $"process {id} still running");
        }
    }

    [WindowsFact]
    public async Task TheIdleDeadlineKillsASilentChild()
    {
        using var dir = new TempDirectory();
        var pids = dir.File("pid.txt");
        var script = $"[IO.File]::WriteAllText('{pids}', \"$PID\")\r\nStart-Sleep -Seconds 120";
        var spec = Spec(script) with { IdleTimeout = TimeSpan.FromSeconds(4) };
        Assert.Equal(AIError.Timeout, await StreamErrorAsync(CliRunner.Stream(spec, new ClaudeLineParser(), CancellationToken.None)));
        Assert.True(await ProcessGoneAsync(pids));
    }

    [WindowsFact]
    public async Task ANonZeroExitIsACliFailure()
    {
        var spec = Spec("[Console]::In.ReadToEnd() | Out-Null\r\nexit 3");
        Assert.Equal(AIError.CliFailed("claude", 3), await StreamErrorAsync(CliRunner.Stream(spec, new ClaudeLineParser(), CancellationToken.None)));
    }

    [WindowsFact]
    public async Task AMissingProgramIsReportedWithItsPath()
    {
        var missing = Path.Combine(Path.GetTempPath(), "gn-missing", "claude.exe");
        var spec = Spec("exit 0") with { Program = missing };
        Assert.Equal(AIError.CliNotFound("claude", missing), await StreamErrorAsync(CliRunner.Stream(spec, new ClaudeLineParser(), CancellationToken.None)));
    }

    [WindowsFact]
    public void TheJobObjectEndsTheChildWhenItIsClosed()
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 120 127.0.0.1")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };
        using var process = Process.Start(info)!;
        try
        {
            var job = ProcessJob.TryAttach(process);
            Assert.NotNull(job);
            Assert.False(process.HasExited);

            // Closing the last handle is what happens when the app itself dies: the child must go with it.
            job.Dispose();
            Assert.True(process.WaitForExit(10_000), "the child survived the job being closed");
        }
        finally
        {
            ProcessSupport.Kill(process);
        }
    }

    [WindowsFact]
    public async Task ACmdShimIsResolvedToItsExecutableAndRun()
    {
        using var dir = new TempDirectory();

        // cmd.exe stands in for a native CLI (it needs no resource files beside it): the shim is the shape npm writes for a package with
        // a native binary.
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), dir.File("real.exe"));
        File.WriteAllText(dir.File("claude.cmd"), "@ECHO off\r\n\"%dp0%\\real.exe\" %*\r\n");
        Assert.Equal(dir.File("claude.cmd"), AgentDiscovery.FindProgram("claude", [dir.Path]));
        var outcome = await ProcessSupport.CaptureAsync("claude", dir.File("claude.cmd"), ["/d", "/c", "echo hello-from-the-shim"], null, TimeSpan.FromSeconds(20), [], CancellationToken.None);
        Assert.True(outcome.Ran, outcome.FailureReason);
        Assert.Contains("hello-from-the-shim", outcome.Output, StringComparison.Ordinal);
    }

    [WindowsFact]
    public async Task AShimThatWouldNeedTheShellIsRefusedAndNothingStarts()
    {
        using var dir = new TempDirectory();
        var marker = dir.File("ran.txt");
        File.WriteAllText(dir.File("claude.cmd"), $"@ECHO off\r\necho ran > \"{marker}\"\r\ncmd /c %*\r\n");
        var outcome = await ProcessSupport.CaptureAsync("claude", dir.File("claude.cmd"), ["--version"], null, TimeSpan.FromSeconds(10), [], CancellationToken.None);
        Assert.False(outcome.Ran);
        Assert.False(File.Exists(marker));
    }

    [WindowsFact]
    public async Task CaptureReturnsOutputAndTimesOut()
    {
        var quick = await ProcessSupport.CaptureAsync("claude", PowerShell, Encoded("[Console]::Out.Write('hello')"), null, TimeSpan.FromSeconds(30), [], CancellationToken.None);
        Assert.True(quick.Ran && quick.Succeeded);
        Assert.Contains("hello", quick.Output, StringComparison.Ordinal);
        var slow = await ProcessSupport.CaptureAsync("claude", PowerShell, Encoded("Start-Sleep -Seconds 60"), null, TimeSpan.FromSeconds(3), [], CancellationToken.None);
        Assert.False(slow.Ran);
        Assert.Contains("didn’t answer", slow.FailureReason, StringComparison.Ordinal);
    }
}
