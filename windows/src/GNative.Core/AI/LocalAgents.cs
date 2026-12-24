using System.Text.Json.Nodes;

namespace GNative.Core.AI;

/// <summary>
/// A CLI found on the machine. The e-mail and other account data the CLIs print are discarded: only the signed-in boolean is kept.
/// </summary>
public sealed record LocalAgent(AgentKind Kind, string Version, bool SignedIn, string Path);

/// <summary>What the search concluded about a CLI.</summary>
public abstract record AgentState
{
    private AgentState()
    {
    }

    /// <summary>Installed and signed in.</summary>
    public static AgentState Ready { get; } = new ReadyState();

    /// <summary>Installed but not signed in.</summary>
    public static AgentState NotSignedIn { get; } = new NotSignedInState();

    /// <summary>Not found in the folders searched.</summary>
    public static AgentState NotFound { get; } = new NotFoundState();

    /// <summary>The hand-picked path does not work (gone, not a file, not executable).</summary>
    public static AgentState ManualPathInvalid { get; } = new ManualPathInvalidState();

    /// <summary>Found but it did not run (permission, deadline, invalid format...); the text says why.</summary>
    public static AgentState FailedToRun(string reason) => new FailedToRunState(reason);

    public sealed record ReadyState : AgentState;

    public sealed record NotSignedInState : AgentState;

    public sealed record NotFoundState : AgentState;

    public sealed record ManualPathInvalidState : AgentState;

    public sealed record FailedToRunState(string Reason) : AgentState;
}

/// <summary>The state of a CLI, with the reason and the path, for the Settings screen.</summary>
/// <param name="Kind">Which CLI.</param>
/// <param name="State">What was found.</param>
/// <param name="Path">The path used or tried (the manual one, if there was one).</param>
/// <param name="Version">The version it printed.</param>
public sealed record AgentReport(AgentKind Kind, AgentState State, string? Path, string? Version)
{
    public bool IsReady => State is AgentState.ReadyState;

    /// <summary>One English line with the state, the reason and the path.</summary>
    public string Describe()
    {
        var name = Kind.BinaryName();
        var at = Path is null ? string.Empty : $" at {Path}";
        return State switch
        {
            AgentState.ReadyState => $"{name} {Version ?? "(unknown version)"}{at}",
            AgentState.NotSignedInState => $"{name} is installed{at} but not signed in. Run `{name}` in a terminal to sign in.",
            AgentState.NotFoundState => $"{name} wasn’t found in PATH, your login shell’s PATH or the usual folders. Use Locate… to choose it.",
            AgentState.ManualPathInvalidState => $"The {name} file you chose is missing or not executable{at}.",
            AgentState.FailedToRunState failed => $"{name}{at} failed to run: {failed.Reason}.",
            _ => name,
        };
    }

    internal LocalAgent? ToLocalAgent()
    {
        if (Version is null || Path is null)
        {
            return null;
        }

        return State switch
        {
            AgentState.ReadyState => new LocalAgent(Kind, Version, true, Path),
            AgentState.NotSignedInState => new LocalAgent(Kind, Version, false, Path),
            _ => null,
        };
    }
}

public static class LocalAgents
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Finds <c>claude</c> and <c>codex</c> (manual path, <c>PATH</c>, login shell, usual folders).</summary>
    public static async Task<IReadOnlyList<LocalAgent>> DetectAsync(AgentSearch search, CancellationToken cancellationToken = default)
    {
        var reports = await InspectAsync(search, cancellationToken);
        return reports.Select(report => report.ToLocalAgent()).OfType<LocalAgent>().ToList();
    }

    /// <summary>Like <see cref="DetectAsync(AgentSearch, CancellationToken)"/>, with the given folders and no manual path (tests with a fake binary).</summary>
    public static async Task<IReadOnlyList<LocalAgent>> DetectAsync(IReadOnlyList<string> dirs, CancellationToken cancellationToken = default)
    {
        var reports = await InspectAsync(dirs, [null, null], cancellationToken);
        return reports.Select(report => report.ToLocalAgent()).OfType<LocalAgent>().ToList();
    }

    /// <summary>The state of <c>claude</c> and <c>codex</c> (always two reports, in that order), with the reason for each failure.</summary>
    public static async Task<IReadOnlyList<AgentReport>> InspectAsync(AgentSearch search, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(search);
        var dirs = await search.DefaultSearchDirsAsync(cancellationToken);
        return await InspectAsync(dirs, [search.ManualPath(AgentKind.Claude), search.ManualPath(AgentKind.Codex)], cancellationToken);
    }

    /// <summary>Like <see cref="InspectAsync(AgentSearch, CancellationToken)"/>, with the given folders and manual paths <c>[claude, codex]</c>.</summary>
    public static async Task<IReadOnlyList<AgentReport>> InspectAsync(
        IReadOnlyList<string> dirs, IReadOnlyList<string?> manual, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dirs);
        ArgumentNullException.ThrowIfNull(manual);
        var claude = InspectAsync(AgentKind.Claude, dirs, manual.Count > 0 ? manual[0] : null, cancellationToken);
        var codex = InspectAsync(AgentKind.Codex, dirs, manual.Count > 1 ? manual[1] : null, cancellationToken);
        return await Task.WhenAll(claude, codex);
    }

    private static async Task<AgentReport> InspectAsync(AgentKind kind, IReadOnlyList<string> dirs, string? manual, CancellationToken cancellationToken)
    {
        var report = new AgentReport(kind, AgentState.NotFound, manual, null);
        string path;
        try
        {
            path = AgentDiscovery.Resolve(kind, dirs, manual);
        }
        catch (AIException error)
        {
            return error.Error.ProgramPath is not null ? report with { State = AgentState.ManualPathInvalid } : report;
        }

        report = report with { Path = path };
        var environment = ProcessSupport.BuildEnvironment(ProcessSupport.CurrentEnvironment(), dirs, []);
        var cli = kind.BinaryName();
        var probe = await ProcessSupport.CaptureAsync(cli, path, ["--version"], environment, ProbeTimeout, dirs, cancellationToken);
        if (!probe.Ran)
        {
            return report with { State = AgentState.FailedToRun(probe.FailureReason) };
        }

        var words = probe.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var version = words.Length == 0 ? null : kind == AgentKind.Claude ? words[0] : words[^1];
        if (version is null)
        {
            return report with { State = AgentState.FailedToRun("it printed no version") };
        }

        report = report with { Version = version };
        var signedIn = await IsSignedInAsync(kind, path, environment, dirs, cancellationToken);
        return report with { State = signedIn ? AgentState.Ready : AgentState.NotSignedIn };
    }

    private static async Task<bool> IsSignedInAsync(
        AgentKind kind, string path, IReadOnlyDictionary<string, string> environment, IReadOnlyList<string> dirs, CancellationToken cancellationToken)
    {
        var cli = kind.BinaryName();
        if (kind == AgentKind.Claude)
        {
            // claude auth status prints JSON (with e-mail and organization): only loggedIn matters.
            var status = await ProcessSupport.CaptureAsync(cli, path, ["auth", "status"], environment, ProbeTimeout, dirs, cancellationToken);
            return status.Ran && JsonNav.ParseObject(status.Output.Trim())?.Bool("loggedIn") == true;
        }

        var login = await ProcessSupport.CaptureAsync(cli, path, ["login", "status"], environment, ProbeTimeout, dirs, cancellationToken);
        if (!login.Ran || !login.Succeeded)
        {
            return false;
        }

        var lower = login.Output.ToLowerInvariant();
        return lower.Contains("logged in", StringComparison.Ordinal) && !lower.Contains("not logged in", StringComparison.Ordinal);
    }
}
