using System.Text.RegularExpressions;

namespace GNative.Core.AI;

/// <summary>What to start: the real executable and the arguments that go before the CLI's own.</summary>
internal readonly record struct ResolvedProgram(string FileName, IReadOnlyList<string> PrefixArguments);

/// <summary>
/// Windows installs Node CLIs as <c>.cmd</c> shims (<c>claude.cmd</c>, <c>codex.cmd</c>). Starting a shim means <c>cmd.exe</c>, which
/// re-parses the command line, and our arguments carry arbitrary text (the system prompt). So the shim is never run: its text is read and
/// the real target (a native <c>.exe</c>, or <c>node.exe</c> plus the CLI's <c>.js</c> entry) is started directly, with the arguments
/// passed as a plain list. A shim that cannot be understood fails with <see cref="AIErrorKind.CliSpawnFailed"/>.
/// </summary>
internal static partial class ProgramResolver
{
    [GeneratedRegex("\"([^\"]+)\"")]
    private static partial Regex QuotedPattern();

    [GeneratedRegex("%~?dp0%?", RegexOptions.IgnoreCase)]
    private static partial Regex ShimDirPattern();

    private const long MaxShimBytes = 64 * 1024;

    /// <summary>The program to start for <paramref name="program"/>. Only <c>.cmd</c> and <c>.bat</c> files on Windows are changed.</summary>
    public static ResolvedProgram Resolve(string cli, string program, IReadOnlyList<string> searchDirs, bool windows)
    {
        var extension = Path.GetExtension(program);
        if (!windows || !(extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) || extension.Equals(".bat", StringComparison.OrdinalIgnoreCase)))
        {
            return new ResolvedProgram(program, []);
        }

        string text;
        try
        {
            var info = new FileInfo(program);
            if (info.Length > MaxShimBytes)
            {
                throw new AIException(AIError.CliSpawnFailed(cli, program, "the .cmd file is too large to be a shim"));
            }

            text = File.ReadAllText(program);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new AIException(AIError.CliSpawnFailed(cli, program, "the .cmd file cannot be read"));
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(program)) ?? string.Empty;
        return ParseShim(cli, program, text, directory, searchDirs);
    }

    internal static ResolvedProgram ParseShim(string cli, string program, string shimText, string shimDirectory, IReadOnlyList<string> searchDirs)
    {
        var target = FindTarget(shimText, shimDirectory)
            ?? throw new AIException(AIError.CliSpawnFailed(cli, program, "the .cmd shim is not one this app can run safely; install the native build or use Locate"));
        if (!File.Exists(target))
        {
            throw new AIException(AIError.CliSpawnFailed(cli, program, "the .cmd shim points to a file that is missing"));
        }

        var extension = Path.GetExtension(target);
        if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return new ResolvedProgram(target, []);
        }

        if (extension is ".js" or ".mjs" or ".cjs")
        {
            var node = FindNode(shimDirectory, searchDirs)
                ?? throw new AIException(AIError.CliSpawnFailed(cli, program, "the CLI needs Node.js, which was not found"));
            return new ResolvedProgram(node, [target]);
        }

        throw new AIException(AIError.CliSpawnFailed(cli, program, "the .cmd shim does not start a program this app can run"));
    }

    /// <summary>The path the shim ends up running: the last quoted path next to <c>%*</c> that starts at the shim's folder.</summary>
    internal static string? FindTarget(string shimText, string shimDirectory)
    {
        var lines = shimText.Split('\n');
        for (var index = lines.Length - 1; index >= 0; index--)
        {
            if (!lines[index].Contains("%*", StringComparison.Ordinal))
            {
                continue;
            }

            var quoted = QuotedPattern().Matches(lines[index]).Select(match => match.Groups[1].Value).ToList();
            for (var i = quoted.Count - 1; i >= 0; i--)
            {
                if (!ShimDirPattern().IsMatch(quoted[i]))
                {
                    continue;
                }

                var separator = Path.DirectorySeparatorChar;
                var expanded = ShimDirPattern().Replace(quoted[i], shimDirectory.TrimEnd('/', '\\') + separator).Replace('\\', separator);

                // Any other variable is something this reader does not understand.
                if (expanded.Contains('%', StringComparison.Ordinal))
                {
                    return null;
                }

                return Path.GetFullPath(expanded);
            }
        }

        return null;
    }

    private static string? FindNode(string shimDirectory, IReadOnlyList<string> searchDirs)
    {
        var local = Path.Combine(shimDirectory, "node.exe");
        if (File.Exists(local))
        {
            return local;
        }

        foreach (var directory in searchDirs)
        {
            var candidate = Path.Combine(directory, "node.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
