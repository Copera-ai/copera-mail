using GNative.Core.AI;

namespace GNative.Core.Tests.AI;

// The Windows side of starting the CLIs: .cmd shims are read, never run. These tests use plain files, so they run on every system.
public sealed class ShimResolverTests
{
    // The shape npm writes for a Node CLI (fictitious package paths).
    private const string NpmShim = """
        @ECHO off
        GOTO start
        :find_dp0
        SET dp0=%~dp0
        EXIT /b
        :start
        SETLOCAL
        CALL :find_dp0

        IF EXIST "%dp0%\node.exe" (
          SET "_prog=%dp0%\node.exe"
        ) ELSE (
          SET "_prog=node"
          SET PATHEXT=%PATHEXT:;.JS;=;%
        )

        endLocal & goto #_undefined_# 2>NUL || title %COMSPEC% & "%_prog%"  "%dp0%\node_modules\@example\agent\cli.js" %*
        """;

    private const string NativeShim = "@ECHO off\r\n\"%~dp0\\bin\\agent.exe\" %*\r\n";

    private static string Write(TempDirectory dir, string relative, string content)
    {
        var path = Path.Combine(dir.Path, relative.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void ANodeShimBecomesNodePlusTheEntryScript()
    {
        using var dir = new TempDirectory();
        var shim = Write(dir, "agent.cmd", NpmShim);
        var script = Write(dir, @"node_modules\@example\agent\cli.js", "// entry");
        var node = Write(dir, "node.exe", "x");
        var resolved = ProgramResolver.Resolve("claude", shim, [], windows: true);
        Assert.Equal(node, resolved.FileName);
        Assert.Equal([Path.GetFullPath(script)], resolved.PrefixArguments);
    }

    [Fact]
    public void NodeIsFoundInTheSearchFoldersWhenTheShimHasNoneBesideIt()
    {
        using var dir = new TempDirectory();
        using var tools = new TempDirectory();
        var shim = Write(dir, "agent.cmd", NpmShim);
        Write(dir, @"node_modules\@example\agent\cli.js", "// entry");
        var node = Write(tools, "node.exe", "x");
        Assert.Equal(node, ProgramResolver.Resolve("claude", shim, [tools.Path], windows: true).FileName);

        var failure = Assert.Throws<AIException>(() => ProgramResolver.Resolve("claude", shim, [], windows: true)).Error;
        Assert.Equal(AIErrorKind.CliSpawnFailed, failure.Kind);
        Assert.Contains("Node", failure.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ANativeTargetIsStartedDirectly()
    {
        using var dir = new TempDirectory();
        var shim = Write(dir, "agent.cmd", NativeShim);
        var exe = Write(dir, @"bin\agent.exe", "x");
        var resolved = ProgramResolver.Resolve("codex", shim, [], windows: true);
        Assert.Equal(Path.GetFullPath(exe), resolved.FileName);
        Assert.Empty(resolved.PrefixArguments);
    }

    [Fact]
    public void OnlyCmdAndBatFilesOnWindowsAreTouched()
    {
        Assert.Equal("agent.exe", ProgramResolver.Resolve("claude", "agent.exe", [], windows: true).FileName);
        Assert.Equal("agent", ProgramResolver.Resolve("claude", "agent", [], windows: true).FileName);
        Assert.Equal("agent.cmd", ProgramResolver.Resolve("claude", "agent.cmd", [], windows: false).FileName);
    }

    [Fact]
    public void ShimsThatCannotBeUnderstoodAreRefusedNeverRunThroughTheShell()
    {
        using var dir = new TempDirectory();
        var cases = new Dictionary<string, string>
        {
            ["no-target.cmd"] = "@echo off\r\necho hello\r\n",
            ["variable.cmd"] = "@echo off\r\n\"%dp0%\\%OTHER%\\agent.exe\" %*\r\n",
            ["script.cmd"] = "@echo off\r\n\"%dp0%\\agent.ps1\" %*\r\n",
            ["missing-target.cmd"] = "@echo off\r\n\"%dp0%\\gone.exe\" %*\r\n",
            ["shell.cmd"] = "@echo off\r\ncmd /c %*\r\n",
        };
        foreach (var (name, text) in cases)
        {
            var shim = Write(dir, name, text);
            var error = Assert.Throws<AIException>(() => ProgramResolver.Resolve("claude", shim, [], windows: true)).Error;
            Assert.Equal(AIErrorKind.CliSpawnFailed, error.Kind);
            Assert.Equal(shim, error.ProgramPath);
        }
    }

    [Fact]
    public void ABigFileIsNotAShim()
    {
        using var dir = new TempDirectory();
        var big = Write(dir, "big.cmd", new string('x', 100_000));
        Assert.Equal(AIErrorKind.CliSpawnFailed, Assert.Throws<AIException>(() => ProgramResolver.Resolve("claude", big, [], windows: true)).Error.Kind);
    }

    [Fact]
    public void FindTargetReadsTheLastQuotedPathNextToTheArguments()
    {
        var target = ProgramResolver.FindTarget(NpmShim, Path.Combine(Path.GetTempPath(), "shimdir"));
        Assert.Equal(Path.Combine(Path.GetTempPath(), "shimdir", "node_modules", "@example", "agent", "cli.js"), target);
        Assert.Null(ProgramResolver.FindTarget("@echo off\r\n", "/x"));
    }

    [Fact]
    public async Task ASearchOfADirectoryWithAShimStartsTheRealProgramPath()
    {
        // The capture path goes through the same resolution: a shim that cannot be run safely is reported, not started.
        using var dir = new TempDirectory();
        var shim = Write(dir, "claude.cmd", "@echo off\r\ncmd /c %*\r\n");
        if (!OperatingSystem.IsWindows())
        {
            // Off Windows the file is just a file; the resolution under test is Windows-only.
            return;
        }

        var outcome = await ProcessSupport.CaptureAsync("claude", shim, ["--version"], null, TimeSpan.FromSeconds(5), [], CancellationToken.None);
        Assert.False(outcome.Ran);
        Assert.Contains("shim", outcome.FailureReason, StringComparison.Ordinal);
    }
}
