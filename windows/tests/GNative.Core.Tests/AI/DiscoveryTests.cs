using GNative.Core.AI;

namespace GNative.Core.Tests.AI;

// Port of Tests/GNAITests/DiscoveryTests.swift. The tests that need a fake /bin/sh program run on macOS and Linux; the Windows side of
// the search (.exe before .cmd, the usual Windows folders) is tested here too, on any system, through the explicit "windows" flag.
[Collection("AI CLI processes")]
public sealed class DiscoveryTests
{
    [PosixFact]
    public async Task LoginShellPathIgnoresNoiseAndSplits()
    {
        using var dir = new TempDirectory();
        var shell = dir.Script("fakeshell", "echo noise; printf '__GN_PATH_START__/a/bin:/b/bin__GN_PATH_END__'; echo trailing");
        var dirs = await AgentDiscovery.LoginShellPathAsync(shell, TimeSpan.FromSeconds(3), CancellationToken.None);
        Assert.Equal(["/a/bin", "/b/bin"], dirs);
    }

    [PosixFact]
    public async Task LoginShellPathTimesOut()
    {
        using var dir = new TempDirectory();
        var shell = dir.Script("slowshell", "exec sleep 30");
        var start = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(await AgentDiscovery.LoginShellPathAsync(shell, TimeSpan.FromMilliseconds(200), CancellationToken.None));
        Assert.True(start.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task MissingShellIsNull()
    {
        var missing = Path.Combine(Path.GetTempPath(), "gn-nonexistent", "sh");
        Assert.Null(await AgentDiscovery.LoginShellPathAsync(missing, TimeSpan.FromSeconds(1), CancellationToken.None));
    }

    [Fact]
    public void CommonDirsExpandNvmAndCoverTheList()
    {
        using var home = new TempDirectory();
        foreach (var version in new[] { "v20.1.0", "v22.0.0" })
        {
            Directory.CreateDirectory(Path.Combine(home.Path, ".nvm", "versions", "node", version, "bin"));
        }

        var dirs = AgentDiscovery.CommonDirs(home.Path, new Dictionary<string, string>(), windows: false);
        var normalized = dirs.Select(dir => dir.Replace('\\', '/')).ToList();
        var wanted = new[]
        {
            ".local/bin", ".claude/local", ".npm-global/bin", ".bun/bin", ".volta/bin", ".cargo/bin",
            ".nvm/versions/node/v22.0.0/bin", ".nvm/versions/node/v20.1.0/bin",
        };
        foreach (var relative in wanted)
        {
            Assert.True(normalized.Contains(Path.Combine(home.Path, relative).Replace('\\', '/')), relative);
        }

        Assert.Contains("/opt/homebrew/bin", dirs);
        Assert.Contains("/usr/local/bin", dirs);

        // Newest Node first.
        var newest = dirs.ToList().IndexOf(Path.Combine(home.Path, ".nvm", "versions", "node", "v22.0.0", "bin"));
        var oldest = dirs.ToList().IndexOf(Path.Combine(home.Path, ".nvm", "versions", "node", "v20.1.0", "bin"));
        Assert.True(newest < oldest);
    }

    [Fact]
    public void WindowsCommonDirsCoverTheUsualInstallers()
    {
        var home = Path.Combine(Path.GetTempPath(), "gn-fake-home");
        var env = new Dictionary<string, string>
        {
            ["APPDATA"] = Path.Combine(home, "AppData", "Roaming"),
            ["LOCALAPPDATA"] = Path.Combine(home, "AppData", "Local"),
            ["ProgramFiles"] = Path.Combine(home, "Program Files"),
            ["NVM_SYMLINK"] = Path.Combine(home, "nvm-link"),
        };
        var dirs = AgentDiscovery.CommonDirs(home, env, windows: true);
        foreach (var expected in new[]
        {
            Path.Combine(home, ".local", "bin"),
            Path.Combine(env["APPDATA"], "npm"),
            Path.Combine(home, ".bun", "bin"),
            Path.Combine(env["LOCALAPPDATA"], "Volta", "bin"),
            env["NVM_SYMLINK"],
            Path.Combine(home, "scoop", "shims"),
            Path.Combine(env["ProgramFiles"], "nodejs"),
        })
        {
            Assert.Contains(expected, dirs);
        }

        Assert.DoesNotContain("/usr/bin", dirs);

        // Variables that are not set simply add nothing.
        Assert.NotEmpty(AgentDiscovery.CommonDirs(home, new Dictionary<string, string>(), windows: true));
    }

    [Fact]
    public void MergeDedupesAndKeepsTheProcessFirst()
    {
        var merged = AgentDiscovery.MergeDirs(["/x", "/usr/bin"], ["/x", "/y"], null, null, windows: false);
        Assert.Equal(["/x", "/usr/bin", "/y"], merged.Take(3));
        Assert.Single(merged, "/x");
    }

    [Fact]
    public void MergeIgnoresCaseOnWindows()
    {
        var merged = AgentDiscovery.MergeDirs([@"C:\Tools"], [@"c:\tools"], null, null, windows: true);
        Assert.Single(merged, dir => dir.Equals(@"C:\Tools", StringComparison.OrdinalIgnoreCase));
    }

    [PosixFact]
    public void ResolvePrefersManualAndExplainsABadManualPath()
    {
        using var dir = new TempDirectory();
        var good = dir.Script("claude", "true");
        using var other = new TempDirectory();
        other.Script("claude", "true");
        var dirs = new[] { other.Path };
        Assert.Equal(good, AgentDiscovery.Resolve(AgentKind.Claude, dirs, good));

        var missing = dir.File("gone");
        var error = Assert.Throws<AIException>(() => AgentDiscovery.Resolve(AgentKind.Claude, dirs, missing)).Error;
        Assert.Equal(AIError.CliNotFound("claude", missing), error);
        Assert.Contains("gone", error.Description, StringComparison.Ordinal);
        Assert.Equal(AIError.CliNotFound("codex"), Assert.Throws<AIException>(() => AgentDiscovery.Resolve(AgentKind.Codex, dirs, null)).Error);
    }

    [PosixFact]
    public async Task ManualPathRoundtripOnAnIsolatedSearch()
    {
        var missingShell = Path.Combine(Path.GetTempPath(), "gn-nonexistent", "sh");
        var search = new AgentSearch(missingShell, new Dictionary<string, string> { ["PATH"] = "/usr/bin" });
        const string Path1 = "/tmp/zz-codex";
        search.SetManualPath(AgentKind.Codex, Path1);
        Assert.Equal(Path1, search.ManualPath(AgentKind.Codex));
        search.SetManualPath(AgentKind.Codex, null);
        Assert.Null(search.ManualPath(AgentKind.Codex));

        // The login shell is missing: the search still returns the process PATH and the usual folders, and does not run it again.
        var dirs = await search.DefaultSearchDirsAsync();
        Assert.Equal("/usr/bin", dirs[0]);
        Assert.Contains("/opt/homebrew/bin", dirs);
    }

    [PosixFact]
    public void ValidateManualPathReasons()
    {
        using var dir = new TempDirectory();
        Assert.Contains("nope", AgentDiscovery.ValidateManualPath(dir.File("nope")), StringComparison.Ordinal);
        Assert.Contains("not a file", AgentDiscovery.ValidateManualPath(dir.Path), StringComparison.Ordinal);
        var plain = dir.NonExecutable("plain", "x");
        Assert.Contains("not executable", AgentDiscovery.ValidateManualPath(plain), StringComparison.Ordinal);
        Assert.Null(AgentDiscovery.ValidateManualPath(dir.Script("ok", "true")));
    }

    [Fact]
    public void WindowsSearchPrefersExeOverCmdAndSkipsOtherFiles()
    {
        using var native = new TempDirectory();
        using var npm = new TempDirectory();
        File.WriteAllText(native.File("claude.exe"), "x");
        File.WriteAllText(npm.File("claude.cmd"), "x");
        File.WriteAllText(npm.File("claude.exe"), "x");
        File.WriteAllText(npm.File("codex.txt"), "x");
        File.WriteAllText(npm.File("codex.cmd"), "x");

        // The first folder wins; inside a folder .exe beats .cmd.
        Assert.Equal(native.File("claude.exe"), AgentDiscovery.FindProgram("claude", [native.Path, npm.Path], windows: true));
        Assert.Equal(npm.File("claude.exe"), AgentDiscovery.FindProgram("claude", [npm.Path], windows: true));
        Assert.Equal(npm.File("codex.cmd"), AgentDiscovery.FindProgram("codex", [npm.Path], windows: true));
        Assert.Null(AgentDiscovery.FindProgram("claude", [Path.Combine(npm.Path, "missing")], windows: true));

        Assert.Null(AgentDiscovery.ValidateManualPath(npm.File("codex.cmd"), windows: true));
        Assert.Contains("not executable", AgentDiscovery.ValidateManualPath(npm.File("codex.txt"), windows: true), StringComparison.Ordinal);
    }
}
