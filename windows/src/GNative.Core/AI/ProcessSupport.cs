using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace GNative.Core.AI;

/// <summary>What a captured run produced, or why it did not run.</summary>
/// <param name="Ran">The program started and ended in time.</param>
/// <param name="Succeeded">It ended with exit code 0.</param>
/// <param name="Output">Standard output followed by standard error.</param>
/// <param name="FailureReason">When <paramref name="Ran"/> is false: why (shown to the user).</param>
internal readonly record struct CaptureOutcome(bool Ran, bool Succeeded, string Output, string FailureReason)
{
    public static CaptureOutcome Failed(string reason) => new(false, false, string.Empty, reason);
}

/// <summary>Running child processes: output capture with a deadline, and the helpers the CLI runner shares.</summary>
internal static class ProcessSupport
{
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(3);

    /// <summary>A snapshot of the process environment (case-insensitive on Windows, like the OS).</summary>
    public static IReadOnlyDictionary<string, string> CurrentEnvironment()
    {
        var map = NewEnvironment();
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string name && entry.Value is string value)
            {
                map[name] = value;
            }
        }

        return map;
    }

    private static Dictionary<string, string> NewEnvironment() =>
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>The home folder an environment points to (<c>HOME</c>, or <c>USERPROFILE</c> on Windows).</summary>
    public static string? HomeOf(IReadOnlyDictionary<string, string> environment) =>
        environment.TryGetValue("HOME", out var unix) && unix.Length > 0 ? unix
        : environment.TryGetValue("USERPROFILE", out var windows) && windows.Length > 0 ? windows : null;

    /// <summary>
    /// An environment for the child: <paramref name="baseEnvironment"/> without <paramref name="remove"/>, with <c>PATH</c> widened to
    /// <paramref name="dirs"/> (Node-based CLIs must find <c>node</c>).
    /// </summary>
    public static Dictionary<string, string> BuildEnvironment(
        IReadOnlyDictionary<string, string> baseEnvironment, IEnumerable<string> dirs, IEnumerable<string> remove)
    {
        var environment = NewEnvironment();
        foreach (var (name, value) in baseEnvironment)
        {
            environment[name] = value;
        }

        foreach (var name in remove)
        {
            environment.Remove(name);
        }

        var merged = AgentDiscovery.MergeDirs(dirs, [], HomeOf(environment), environment);
        environment["PATH"] = string.Join(Path.PathSeparator, merged);
        return environment;
    }

    public static ProcessStartInfo CreateStartInfo(
        ResolvedProgram program,
        IEnumerable<string> arguments,
        IReadOnlyDictionary<string, string>? environment,
        string? workingDirectory)
    {
        var info = new ProcessStartInfo(program.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };

        // One argument per item: .NET quotes each for the platform, so no text is ever re-parsed by a shell.
        foreach (var argument in program.PrefixArguments.Concat(arguments))
        {
            info.ArgumentList.Add(argument);
        }

        if (workingDirectory is not null)
        {
            info.WorkingDirectory = workingDirectory;
        }

        if (environment is not null)
        {
            info.Environment.Clear();
            foreach (var (name, value) in environment)
            {
                info.Environment[name] = value;
            }
        }

        return info;
    }

    /// <summary>Kills the child and what it started, for good; a process that is gone is ignored.</summary>
    public static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Already gone (or never started): nothing left to kill.
        }
    }

    /// <summary>Waits a short while for the child to be reaped after a kill, so no zombie outlives the call.</summary>
    public static async Task SettleAsync(Process process)
    {
        using var limit = new CancellationTokenSource(SettleTime);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException)
        {
            // Did not end within the settle time, or never started: nothing more to do.
        }
    }

    /// <summary>
    /// Why a script cannot start, found before trying: a <c>#!</c> line whose interpreter does not exist. Null when fine (and always
    /// null on Windows, which has no shebangs).
    /// </summary>
    public static string? Preflight(string program)
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(program);
            var head = new byte[256];
            var read = stream.Read(head, 0, head.Length);
            if (read < 2 || head[0] != (byte)'#' || head[1] != (byte)'!')
            {
                return null;
            }

            var firstLine = Encoding.UTF8.GetString(head, 2, read - 2).Split('\n', 2)[0];
            var interpreter = firstLine.Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
            return interpreter.Length == 0 || File.Exists(interpreter) ? null : $"bad interpreter: {interpreter}: no such file";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Starts <paramref name="process"/>; retries when the executable was just written (<c>ETXTBSY</c>). Maps the failure to the CLI errors.</summary>
    public static async Task StartAsync(Process process, string cli, string program, CancellationToken cancellationToken)
    {
        if (File.Exists(program) && Preflight(program) is { } reason)
        {
            throw new AIException(AIError.CliSpawnFailed(cli, program, reason));
        }

        var attempts = 0;
        while (true)
        {
            try
            {
                process.Start();
                return;
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException)
            {
                if (!File.Exists(program))
                {
                    throw new AIException(AIError.CliNotFound(cli, program));
                }

                attempts++;
                if (attempts >= 5)
                {
                    throw new AIException(AIError.CliSpawnFailed(cli, program, Describe(error)));
                }

                await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
            }
        }
    }

    public static string Describe(Exception error) => error switch
    {
        Win32Exception win => string.IsNullOrEmpty(win.Message) ? string.Create(CultureInfo.InvariantCulture, $"error {win.NativeErrorCode}") : win.Message,
        _ => error.Message,
    };

    /// <summary>
    /// Runs the program and returns (exit succeeded, stdout and stderr together), or the reason it did not run or did not answer in time.
    /// stdin is empty. <paramref name="environment"/> null inherits the app's.
    /// </summary>
    public static async Task<CaptureOutcome> CaptureAsync(
        string cli,
        string program,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment,
        TimeSpan timeout,
        IReadOnlyList<string> searchDirs,
        CancellationToken cancellationToken)
    {
        ResolvedProgram resolved;
        try
        {
            resolved = ProgramResolver.Resolve(cli, program, searchDirs, OperatingSystem.IsWindows());
        }
        catch (AIException error)
        {
            return CaptureOutcome.Failed(error.Error.Detail ?? error.Error.Description);
        }

        using var process = new Process { StartInfo = CreateStartInfo(resolved, arguments, environment, null) };
        try
        {
            await StartAsync(process, cli, program, cancellationToken);
        }
        catch (AIException error)
        {
            return CaptureOutcome.Failed(error.Error.Detail ?? error.Error.Description);
        }

        using var job = ProcessJob.TryAttach(process);
        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The child did not wait for input and is gone already.
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            var standardOutput = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var standardError = process.StandardError.ReadToEndAsync(deadline.Token);
            await Task.WhenAll(standardOutput, standardError, process.WaitForExitAsync(deadline.Token));
            return new CaptureOutcome(true, process.ExitCode == 0, standardOutput.Result + standardError.Result, string.Empty);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Kill(process);
            await SettleAsync(process);
            var seconds = (long)timeout.TotalSeconds;
            return CaptureOutcome.Failed(string.Create(CultureInfo.InvariantCulture, $"it didn’t answer within {seconds} s"));
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            await SettleAsync(process);
            throw;
        }
    }
}
