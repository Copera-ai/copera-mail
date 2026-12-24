using System.Globalization;

namespace GNative.Core.AI;

/// <summary>Which CLI.</summary>
public enum AgentKind
{
    Claude,
    Codex,
}

public static class AgentKindNames
{
    /// <summary>The executable name (without extension).</summary>
    public static string BinaryName(this AgentKind kind) => kind == AgentKind.Claude ? "claude" : "codex";
}

/// <summary>
/// Finding the <c>claude</c> and <c>codex</c> CLIs.
/// <para>
/// An app opened from the shell menu inherits a short <c>PATH</c>. So the search adds, in order: the path chosen by hand, the process
/// <c>PATH</c>, on macOS and Linux the user's login shell <c>PATH</c> (run once, with a deadline, and kept) and the usual folders. The
/// child runs with the same <c>PATH</c> (Node CLIs need <c>node</c>). On Windows the executables are <c>.exe</c> files, or <c>.cmd</c>
/// shims that <see cref="ProgramResolver"/> turns into the real program.
/// </para>
/// </summary>
public static class AgentDiscovery
{
    /// <summary>Deadline of the login shell (interactive shells with many plugins are slow).</summary>
    public static readonly TimeSpan LoginShellTimeout = TimeSpan.FromSeconds(3);

    private const string MarkStart = "__GN_PATH_START__";
    private const string MarkEnd = "__GN_PATH_END__";

    private static readonly string[] HomeRelativeFirst = [".local/bin", ".claude/local"];
    private static readonly string[] HomeRelativeSecond = [".npm-global/bin", ".bun/bin", ".volta/bin"];
    private static readonly string[] WindowsExtensions = [".exe", ".cmd", ".bat", ".com"];

    /// <summary>Joins the three sources without repeating folders.</summary>
    internal static IReadOnlyList<string> MergeDirs(
        IEnumerable<string> process, IEnumerable<string> login, string? home, IReadOnlyDictionary<string, string>? environment = null) =>
        MergeDirs(process, login, home, environment, OperatingSystem.IsWindows());

    internal static IReadOnlyList<string> MergeDirs(
        IEnumerable<string> process, IEnumerable<string> login, string? home, IReadOnlyDictionary<string, string>? environment, bool windows)
    {
        var seen = new HashSet<string>(windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var merged = new List<string>();
        foreach (var dir in process.Concat(login).Concat(CommonDirs(home, environment ?? new Dictionary<string, string>(), windows)))
        {
            if (dir.Length > 0 && seen.Add(dir))
            {
                merged.Add(dir);
            }
        }

        return merged;
    }

    /// <summary>The usual install folders (on macOS and Linux <c>~/.nvm/versions/node/*/bin</c> is expanded).</summary>
    internal static IReadOnlyList<string> CommonDirs(string? home, IReadOnlyDictionary<string, string> environment, bool? windows = null)
    {
        var dirs = new List<string>();
        if (windows ?? OperatingSystem.IsWindows())
        {
            AddWindowsDirs(dirs, home, environment);
            return dirs;
        }

        if (home is not null)
        {
            dirs.AddRange(HomeRelativeFirst.Select(relative => Path.Combine(home, relative)));
        }

        dirs.AddRange(["/opt/homebrew/bin", "/usr/local/bin"]);
        if (home is not null)
        {
            dirs.AddRange(HomeRelativeSecond.Select(relative => Path.Combine(home, relative)));
            var nvmRoot = Path.Combine(home, ".nvm", "versions", "node");
            try
            {
                // Newest versions first (lexical order, good enough).
                dirs.AddRange(Directory.EnumerateDirectories(nvmRoot).Select(Path.GetFileName).OfType<string>()
                    .OrderByDescending(name => name, StringComparer.Ordinal).Select(version => Path.Combine(nvmRoot, version, "bin")));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // No nvm here.
            }

            dirs.Add(Path.Combine(home, ".cargo", "bin"));
        }

        dirs.AddRange(["/usr/bin", "/bin"]);
        return dirs;
    }

    private static void AddWindowsDirs(List<string> dirs, string? home, IReadOnlyDictionary<string, string> environment)
    {
        void Add(string? root, params string[] relative)
        {
            if (!string.IsNullOrEmpty(root))
            {
                dirs.Add(Path.Combine([root, .. relative]));
            }
        }

        string? Variable(string name) => environment.TryGetValue(name, out var value) && value.Length > 0 ? value : null;

        // The native installer of Claude Code, then npm, bun, pnpm, volta, nvm, scoop, Node's own folder and cargo.
        Add(home, ".local", "bin");
        Add(home, ".claude", "local");
        Add(Variable("APPDATA"), "npm");
        Add(home, ".npm-global");
        Add(home, ".npm-global", "bin");
        Add(home, ".bun", "bin");
        Add(Variable("LOCALAPPDATA"), "pnpm");
        Add(Variable("LOCALAPPDATA"), "Volta", "bin");
        Add(Variable("NVM_SYMLINK"));
        Add(home, "scoop", "shims");
        Add(Variable("ProgramFiles"), "nodejs");
        Add(home, ".cargo", "bin");
    }

    private static bool IsExecutable(string path, bool windows)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        if (windows)
        {
            return WindowsExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        }

        if (OperatingSystem.IsWindows())
        {
            return false;
        }

        var execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return (File.GetUnixFileMode(path) & execute) != 0;
    }

    /// <summary>The first executable with that name in the given folders (on Windows <c>.exe</c> before <c>.cmd</c>).</summary>
    public static string? FindProgram(string name, IEnumerable<string> dirs) => FindProgram(name, dirs, OperatingSystem.IsWindows());

    internal static string? FindProgram(string name, IEnumerable<string> dirs, bool windows)
    {
        foreach (var dir in dirs)
        {
            var candidates = windows ? WindowsExtensions.Select(extension => Path.Combine(dir, name + extension)) : [Path.Combine(dir, name)];
            foreach (var candidate in candidates)
            {
                if (IsExecutable(candidate, windows))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>Checks a path chosen in the panel: it exists, is a file and is executable. Null when fine, otherwise the reason (for the UI).</summary>
    public static string? ValidateManualPath(string path) => ValidateManualPath(path, OperatingSystem.IsWindows());

    internal static string? ValidateManualPath(string path, bool windows)
    {
        if (Directory.Exists(path))
        {
            return $"{path} is not a file";
        }

        if (!File.Exists(path))
        {
            return $"{path} can’t be read";
        }

        return IsExecutable(path, windows) ? null : $"{path} is not executable";
    }

    /// <summary>Resolves the executable: the manual path (if any) or a search in the given folders.</summary>
    /// <exception cref="AIException"><see cref="AIErrorKind.CliNotFound"/>, with the manual path when it is the one that does not work.</exception>
    public static string Resolve(AgentKind kind, IEnumerable<string> dirs, string? manual)
    {
        var cli = kind.BinaryName();
        if (manual is not null)
        {
            return ValidateManualPath(manual) is null ? manual : throw new AIException(AIError.CliNotFound(cli, manual));
        }

        return FindProgram(cli, dirs) ?? throw new AIException(AIError.CliNotFound(cli));
    }

    /// <summary>
    /// <c>$SHELL -lic 'printf ...$PATH'</c> with a deadline. Markers surround the value because interactive shells may print noise
    /// (plugin messages). Null if it failed or ran out of time.
    /// </summary>
    internal static async Task<IReadOnlyList<string>?> LoginShellPathAsync(string shell, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var script = string.Create(CultureInfo.InvariantCulture, $"printf '%s%s%s' '{MarkStart}' \"$PATH\" '{MarkEnd}'");
        var result = await ProcessSupport.CaptureAsync("shell", shell, ["-lic", script], null, timeout, [], cancellationToken);
        if (!result.Ran)
        {
            return null;
        }

        var start = result.Output.IndexOf(MarkStart, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += MarkStart.Length;
        var end = result.Output.IndexOf(MarkEnd, start, StringComparison.Ordinal);
        return end < 0 ? null : result.Output[start..end].Split(':', StringSplitOptions.RemoveEmptyEntries);
    }
}

/// <summary>The search state: the login shell <c>PATH</c> (run once) and the paths the user chose with "Locate…". One per app, passed to whoever needs it.</summary>
public sealed class AgentSearch
{
    private readonly string? _shell;
    private readonly IReadOnlyDictionary<string, string> _environment;
    private readonly Lock _gate = new();
    private readonly Dictionary<AgentKind, string> _manual = [];
    private Task<IReadOnlyList<string>>? _loginDirs;

    /// <param name="shell">The login shell to ask for <c>PATH</c>; null uses <c>$SHELL</c> (or zsh). Ignored on Windows.</param>
    /// <param name="environment">The environment to read <c>PATH</c> and the home folder from; null uses the process one.</param>
    public AgentSearch(string? shell = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        _shell = shell;
        _environment = environment ?? ProcessSupport.CurrentEnvironment();
    }

    /// <summary>Sets (or clears, with null) the path the user chose in "Locate…". The app keeps it in preferences and calls this on launch and on every change.</summary>
    public void SetManualPath(AgentKind kind, string? path)
    {
        lock (_gate)
        {
            if (path is null)
            {
                _manual.Remove(kind);
            }
            else
            {
                _manual[kind] = path;
            }
        }
    }

    /// <summary>The hand-picked path of that CLI, if any.</summary>
    public string? ManualPath(AgentKind kind)
    {
        lock (_gate)
        {
            return _manual.GetValueOrDefault(kind);
        }
    }

    /// <summary>Forgets the stored login shell <c>PATH</c>: the next search runs the shell again ("Re-check").</summary>
    public void RefreshSearchCache()
    {
        lock (_gate)
        {
            _loginDirs = null;
        }
    }

    /// <summary>Runs the login shell now, if it has not run. Call off the UI thread, at app start.</summary>
    public async Task PrewarmAsync(CancellationToken cancellationToken = default) => await DefaultSearchDirsAsync(cancellationToken);

    /// <summary>
    /// Where to look for the CLIs: process <c>PATH</c>, login shell <c>PATH</c> (not on Windows) and the usual folders. The first call
    /// may wait up to 3 s for the login shell; after that it comes from the cache.
    /// </summary>
    public async Task<IReadOnlyList<string>> DefaultSearchDirsAsync(CancellationToken cancellationToken = default)
    {
        var process = (_environment.GetValueOrDefault("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var login = await LoginDirsAsync(cancellationToken);
        return AgentDiscovery.MergeDirs(process, login, ProcessSupport.HomeOf(_environment), _environment);
    }

    private Task<IReadOnlyList<string>> LoginDirsAsync(CancellationToken cancellationToken)
    {
        // One login shell for everybody: concurrent first searches share the same run. It has its own deadline, so a caller that stops
        // waiting does not cancel it for the others.
        lock (_gate)
        {
            _loginDirs ??= RunLoginShellAsync();
            return _loginDirs.WaitAsync(cancellationToken);
        }
    }

    private async Task<IReadOnlyList<string>> RunLoginShellAsync()
    {
        if (OperatingSystem.IsWindows())
        {
            return [];
        }

        var shell = _shell ?? _environment.GetValueOrDefault("SHELL") ?? "/bin/zsh";
        return await AgentDiscovery.LoginShellPathAsync(shell, AgentDiscovery.LoginShellTimeout, CancellationToken.None) ?? [];
    }

    /// <summary>Resolves a CLI's executable with the manual path and the default search.</summary>
    /// <exception cref="AIException"><see cref="AIErrorKind.CliNotFound"/>.</exception>
    public async Task<string> ResolveAgentAsync(AgentKind kind, CancellationToken cancellationToken = default)
    {
        var dirs = await DefaultSearchDirsAsync(cancellationToken);
        return AgentDiscovery.Resolve(kind, dirs, ManualPath(kind));
    }
}
