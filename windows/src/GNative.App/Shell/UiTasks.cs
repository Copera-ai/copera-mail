namespace GNative.App.Shell;

/// <summary>
/// Button handlers start work with <c>_ = SomethingAsync()</c>; an exception in it would vanish and leave the screen as it was. This
/// keeps the failure in the crash log (the type and the stack, never mail text) and tells the caller, so the screen can recover.
/// </summary>
internal static class UiTasks
{
    /// <summary>Runs the work; an exception other than a cancellation is written to the crash log and given to <paramref name="failed"/>.</summary>
    public static async Task RunAsync(Func<Task> work, Action<Exception>? failed = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        try
        {
            await work();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Program.ReportCrash(error);
            failed?.Invoke(error);
        }
    }
}
