using System.Diagnostics;
using System.Text.Json.Nodes;
using GNative.Core.AI;

namespace GNative.Core.Tests.AI;

/// <summary>Skipped on Windows: the test runs a <c>/bin/sh</c> script as the fake CLI.</summary>
public sealed class PosixFactAttribute : FactAttribute
{
    public PosixFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "needs /bin/sh";
        }
    }
}

/// <summary>Skipped everywhere except Windows: it exercises the .cmd shims, PowerShell children and the job object.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Windows only";
        }
    }
}

/// <summary>A temporary directory removed when the value goes away.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gn-ai-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    /// <summary>Writes an executable <c>/bin/sh</c> script.</summary>
    public string Script(string name, string body)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("shell scripts need a POSIX system");
        }

        var file = File(name);
        System.IO.File.WriteAllText(file, "#!/bin/sh\n" + body + "\n");
        System.IO.File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        return file;
    }

    /// <summary>An executable whose shebang names an interpreter that does not exist: it can be found but never started.</summary>
    public string BrokenScript(string name)
    {
        // The script is already executable; only its content changes.
        var file = Script(name, string.Empty);
        System.IO.File.WriteAllText(file, "#!/nonexistent/interp\n");
        return file;
    }

    /// <summary>Writes a file without execute permission.</summary>
    public string NonExecutable(string name, string content)
    {
        if (OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("permission bits are a POSIX thing");
        }

        var file = File(name);
        System.IO.File.WriteAllText(file, content);
        System.IO.File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return file;
    }

    public string Read(string name)
    {
        var file = File(name);
        return System.IO.File.Exists(file) ? System.IO.File.ReadAllText(file) : string.Empty;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is harmless.
        }
    }
}

internal static class AITestHelpers
{
    public static async Task<List<AIChunk>> CollectAsync(IAsyncEnumerable<AIChunk> stream)
    {
        var chunks = new List<AIChunk>();
        await foreach (var chunk in stream)
        {
            chunks.Add(chunk);
        }

        return chunks;
    }

    public static AIRequest SimpleRequest(AITask task) => new(task, "sys", [AIMessage.User("hello")], 100);

    public static AIRequest CliRequest(Effort? effort = null, bool fast = false) =>
        new(AITask.Draft, "SYS PROMPT", [AIMessage.User("PRIVATE BODY")], 100, effort, fast);

    /// <summary>The error a call fails with (fails the test if it succeeds or fails otherwise).</summary>
    public static async Task<AIError> ErrorOfAsync(Func<Task> action)
    {
        var failure = await Assert.ThrowsAsync<AIException>(action);
        return failure.Error;
    }

    public static async Task<AIError> StreamErrorAsync(IAsyncEnumerable<AIChunk> stream) =>
        await ErrorOfAsync(async () => await AIStreams.CollectTextAsync(stream));

    /// <summary>Polls until <paramref name="condition"/> holds (up to <paramref name="seconds"/>).</summary>
    public static async Task<bool> EventuallyAsync(Func<bool> condition, double seconds = 3)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed.TotalSeconds < seconds)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(25);
        }

        return condition();
    }

    /// <summary>Waits for the fake binary to write its pid and then for that process to be gone.</summary>
    public static async Task<bool> ProcessGoneAsync(string pidFile)
    {
        if (!await EventuallyAsync(() => File.Exists(pidFile) && File.ReadAllText(pidFile).Trim().Length > 0, 10))
        {
            return false;
        }

        if (!int.TryParse(File.ReadAllText(pidFile).Trim(), out var pid))
        {
            return false;
        }

        return await EventuallyAsync(() => !IsRunning(pid), 8);
    }

    public static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public static JsonObject Json(RecordedRequest request) => (JsonObject)JsonNode.Parse(request.Body)!;
}
