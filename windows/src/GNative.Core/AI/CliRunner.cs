using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace GNative.Core.AI;

/// <summary>Interprets one stdout line of a CLI.</summary>
internal interface ICliLineParser
{
    IReadOnlyList<AIChunk> Parse(string line);
}

/// <summary>How to run one CLI call.</summary>
/// <param name="Cli">The CLI name, for errors.</param>
/// <param name="Program">The executable (or a <c>.cmd</c> shim, resolved before starting).</param>
/// <param name="Arguments">The arguments.</param>
/// <param name="Stdin">The prompt goes through stdin: the e-mail content never shows in the process list.</param>
/// <param name="EnvironmentRemove">Variables removed from the environment (API keys that would swap the subscription for billing).</param>
/// <param name="TrailingArguments">Arguments that depend on the working directory (Codex's <c>-C &lt;dir&gt; -</c>).</param>
/// <param name="SearchDirs">The folders for <c>PATH</c>.</param>
/// <param name="IdleTimeout">No output for this long ends the call.</param>
/// <param name="TotalTimeout">The longest the call may take.</param>
/// <param name="BaseEnvironment">The environment the child starts from; null is the app's own (tests give one).</param>
internal sealed record CliSpec(
    string Cli,
    string Program,
    IReadOnlyList<string> Arguments,
    string Stdin,
    IReadOnlyList<string> EnvironmentRemove,
    Func<string, IReadOnlyList<string>> TrailingArguments,
    Func<CancellationToken, Task<IReadOnlyList<string>>> SearchDirs,
    TimeSpan IdleTimeout,
    TimeSpan TotalTimeout,
    IReadOnlyDictionary<string, string>? BaseEnvironment = null);

/// <summary>Runs the user's CLIs (<c>claude</c>, <c>codex</c>) as a child process, without tools, with deadlines and cancellation.</summary>
internal static class CliRunner
{
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan DefaultTotalTimeout = TimeSpan.FromSeconds(180);

    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(3);

    /// <summary>Runs the CLI in an empty temporary directory and turns its output into chunks. Leaving the stream early kills the process (and its tree).</summary>
    public static IAsyncEnumerable<AIChunk> Stream(CliSpec spec, ICliLineParser parser, CancellationToken cancellationToken) =>
        StreamGuard.Run(spec.IdleTimeout, spec.TotalTimeout, (activity, token) => RunAsync(spec, parser, activity, token), cancellationToken);

    private static async IAsyncEnumerable<AIChunk> RunAsync(
        CliSpec spec, ICliLineParser parser, StreamActivity activity, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var workdir = Path.Combine(Path.GetTempPath(), "gn-ai-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(workdir);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new AIException(AIError.Io(ProcessSupport.Describe(error)));
        }

        try
        {
            var dirs = await spec.SearchDirs(cancellationToken);
            var resolved = ProgramResolver.Resolve(spec.Cli, spec.Program, dirs, OperatingSystem.IsWindows());
            var environment = ProcessSupport.BuildEnvironment(spec.BaseEnvironment ?? ProcessSupport.CurrentEnvironment(), dirs, spec.EnvironmentRemove);
            var arguments = spec.Arguments.Concat(spec.TrailingArguments(workdir));
            using var process = new Process { StartInfo = ProcessSupport.CreateStartInfo(resolved, arguments, environment, workdir) };
            await ProcessSupport.StartAsync(process, spec.Cli, spec.Program, cancellationToken);
            using var job = ProcessJob.TryAttach(process);

            // The deadlines and the consumer leaving both cancel the token: the child dies, its pipes close and every read below ends.
            using var killOnCancel = cancellationToken.Register(() => ProcessSupport.Kill(process));
            activity.Touch();
            Task? writer = null;
            Task? drain = null;
            try
            {
                writer = WritePromptAsync(process, spec.Stdin);

                // Standard error is read and dropped, so a chatty child can never block on a full pipe.
                drain = process.StandardError.ReadToEndAsync(CancellationToken.None);
                await foreach (var chunk in ReadChunks(process, parser, activity, cancellationToken))
                {
                    yield return chunk;
                    if (chunk is AIChunk.DoneChunk)
                    {
                        yield break;
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();

                // The output ended without the final event: the exit code says what happened.
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                wait.CancelAfter(ExitWait);
                try
                {
                    await process.WaitForExitAsync(wait.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new AIException(AIError.Timeout);
                }

                if (process.ExitCode == 0)
                {
                    throw new AIException(AIError.BadResponse("the CLI ended without a final event"));
                }

                throw new AIException(AIError.CliFailed(spec.Cli, ExitCodeOrNull(process.ExitCode)));
            }
            finally
            {
                ProcessSupport.Kill(process);
                await ProcessSupport.SettleAsync(process);
                if (writer is not null)
                {
                    await ObserveAsync(writer);
                }

                if (drain is not null)
                {
                    await ObserveAsync(drain);
                }
            }
        }
        finally
        {
            TryDelete(workdir);
        }
    }

    /// <summary>Unix reports a child ended by a signal as 128 + the signal; the Swift app calls that "no exit code".</summary>
    private static int? ExitCodeOrNull(int code) => !OperatingSystem.IsWindows() && code > 128 ? null : code;

    private static async IAsyncEnumerable<AIChunk> ReadChunks(
        Process process, ICliLineParser parser, StreamActivity activity, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                yield break;
            }

            activity.Touch();
            foreach (var chunk in parser.Parse(line))
            {
                yield return chunk;
            }
        }
    }

    private static async Task ObserveAsync(Task task)
    {
        try
        {
            await task.WaitAsync(SettleTime);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException or TimeoutException)
        {
            // The child was killed: its pipe closed (or it kept it open too long, which is not worth waiting for).
        }
    }

    /// <summary>Writes the prompt off the reading path, so a child that fills its output before reading everything cannot deadlock us.</summary>
    private static Task WritePromptAsync(Process process, string prompt) => Task.Run(async () =>
    {
        try
        {
            await process.StandardInput.WriteAsync(prompt);
            await process.StandardInput.FlushAsync();
            process.StandardInput.Close();
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The child closed its input (it did not need the prompt, or it was killed).
        }
    });

    private static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A temporary folder that stays is harmless; the OS cleans the temp folder.
        }
    }

    /// <summary>The CLI gets one prompt: the messages become a transcript.</summary>
    public static string Transcript(AIRequest request)
    {
        if (request.Messages.Count == 1)
        {
            return request.Messages[0].Content;
        }

        var text = new StringBuilder();
        for (var index = 0; index < request.Messages.Count; index++)
        {
            if (index > 0)
            {
                text.Append("\n\n");
            }

            text.Append('[').Append(request.Messages[index].RoleName).Append("]\n").Append(request.Messages[index].Content);
        }

        return text.ToString();
    }
}
