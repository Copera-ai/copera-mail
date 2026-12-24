using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace GNative.Core.AI;

/// <summary>
/// A Windows job object with "kill on job close", so a child CLI (and what it starts) dies with the app even if the app crashes or is
/// killed: the OS closes the handle and ends the job. The only Windows call in the Core; it is reached only after an OS check, so the
/// project still builds and tests on macOS.
/// </summary>
internal static class ProcessJob
{
    /// <summary>Puts the process in a kill-on-close job. Null off Windows or when the job could not be made (the tree kill still works).</summary>
    public static IDisposable? TryAttach(Process process)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
        {
            return null;
        }

        return WindowsJob.TryCreate(process);
    }
}

[SupportedOSPlatform("windows")]
internal sealed class WindowsJob : IDisposable
{
    private const int ExtendedLimitInformationClass = 9;
    private const uint KillOnJobClose = 0x2000;

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION on x64 is 144 bytes; LimitFlags is the DWORD at offset 16.
    private const int ExtendedLimitInformationSize = 144;
    private const int LimitFlagsOffset = 16;

    private IntPtr _handle;

    private WindowsJob(IntPtr handle) => _handle = handle;

    public static WindowsJob? TryCreate(Process process)
    {
        var handle = CreateJobObjectW(IntPtr.Zero, null);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        var job = new WindowsJob(handle);
        var information = new byte[ExtendedLimitInformationSize];
        BitConverter.TryWriteBytes(information.AsSpan(LimitFlagsOffset), KillOnJobClose);
        var pinned = GCHandle.Alloc(information, GCHandleType.Pinned);
        try
        {
            var configured = SetInformationJobObject(handle, ExtendedLimitInformationClass, pinned.AddrOfPinnedObject(), (uint)information.Length);
            if (!configured || !AssignProcessToJobObject(handle, process.SafeHandle.DangerousGetHandle()))
            {
                job.Dispose();
                return null;
            }
        }
        catch (InvalidOperationException)
        {
            // The process ended before it could be assigned.
            job.Dispose();
            return null;
        }
        finally
        {
            pinned.Free();
        }

        return job;
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
        {
            // Closing the last handle of a kill-on-close job ends whatever is still in it.
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(IntPtr job, int informationClass, IntPtr information, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
