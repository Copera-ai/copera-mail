using GNative.Updates;

namespace GNative.Desktop.Updates;

/// <summary>
/// An updater that reports a fictitious update as ready (<c>--fake-update</c>), for screenshots and rehearsals of the update
/// window. It installs nothing: "restart" does nothing.
/// </summary>
public sealed class PreviewUpdates : IUpdateService
{
    public const string SampleNotes = """
        - **Faster search**: results appear as you type, across all of your sample inboxes.
        - **Archive in one key**: press E to archive the open conversation.
        - Fixed: a <b>sample</b> note with markup shows exactly as typed.
        """;

    public event EventHandler? StatusChanged
    {
        add { }
        remove { }
    }

    public string? CurrentVersion => "0.3.0";

    public UpdateStatus Status { get; } = new() { Phase = UpdatePhase.ReadyToRestart, Version = "0.4.0", Progress = 100, Notes = SampleNotes };

    public bool AutomaticChecks { get; set; }

    public void Start()
    {
    }

    public Task CheckAsync() => Task.CompletedTask;

    public Task<bool> RestartToUpdateAsync() => Task.FromResult(true);

    public bool IsRestarting => false;

    public bool ApplyOnExit() => false;

    public void CancelRestart()
    {
    }

    public void Dispose()
    {
    }
}
