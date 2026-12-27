using GNative.Desktop.ViewModels;
using GNative.Updates;

// CA1822: x:Bind in the main window reads these through the instance, so they cannot be static.
#pragma warning disable CA1822

namespace GNative.Desktop.Updates;

/// <summary>What the "A new version is available" window says. The app only draws it.</summary>
public sealed record UpdatePrompt(
    string Version,
    string Title,
    string Summary,
    string NotesHeading,
    IReadOnlyList<ReleaseNoteBlock> Notes,
    string RestartText,
    string LaterText)
{
    /// <summary>False for a feed entry without release notes: the window then has no "What's new" block.</summary>
    public bool HasNotes => Notes.Count > 0;
}

/// <summary>
/// What the main window shows about updates: the "Restart to update" item of the rail, the update window, and the "Preview"
/// label of the title area. This build shows sample data only, so the label says so.
/// </summary>
/// <remarks>
/// The window opens by itself once per version, never while a composer holds unsaved text (the host tells the model through
/// <see cref="IsComposing"/> and calls <see cref="TryPrompt"/> again when that changes). "Later" is just closing it: the version
/// stays marked as shown for this run, so it asks again only at the next launch. The rail item always opens it, with
/// <see cref="ShowPrompt"/>.
/// </remarks>
public sealed class UpdatesModel : ObservableObject, IDisposable
{
    /// <summary>The rail item pulses this many times in a row...</summary>
    public const int PulseCount = 3;

    /// <summary>...and again after this long, while the update waits.</summary>
    public static readonly TimeSpan PulseInterval = TimeSpan.FromSeconds(30);

    private readonly IUpdateService _service;
    private readonly string _version;
    private readonly HashSet<string> _shown = [];

    /// <param name="service">The update service.</param>
    /// <param name="version">The program's own version, for a build that was not installed by the setup.</param>
    public UpdatesModel(IUpdateService service, string version)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrEmpty(version);
        _service = service;
        _version = service.CurrentVersion ?? version;
        service.StatusChanged += OnStatusChanged;
    }

    /// <summary>Raised on the UI thread when the update window should open. Without a handler nothing is marked as shown.</summary>
    public event EventHandler<UpdatePrompt>? PromptRequested;

    /// <summary>True while a composer holds text that is not worth losing. Set by the window; null means never.</summary>
    public Func<bool>? IsComposing { get; set; }

    public string PreviewLabel => "Preview · sample data";

    /// <summary>Shown when hovering the preview label.</summary>
    public string PreviewToolTip => $"Copera Mail {_version}. A preview with sample data: Gmail arrives in a later version.";

    /// <summary>A newer version is downloaded and waits for a restart.</summary>
    public bool IsReady => _service.Status.Phase == UpdatePhase.ReadyToRestart;

    public string RestartLabel => "Restart to update";

    public string RestartToolTip => ReadyVersion is { } version
        ? $"Copera Mail {version} is ready — restart to update"
        : "Restart to update";

    public string RestartAutomationName => RestartToolTip;

    /// <summary>The window as it would open now, or null when no update is ready.</summary>
    public UpdatePrompt? Prompt => ReadyVersion is { } version ? BuildPrompt(version) : null;

    /// <summary>Closes the app; the update is installed and the new version opens. Does nothing when no update is ready.</summary>
    public Task<bool> RestartAsync() => _service.RestartToUpdateAsync();

    /// <summary>
    /// Opens the window if this version has not been shown in this run and nothing is being composed. Returns whether it opened.
    /// </summary>
    public bool TryPrompt()
    {
        if (ReadyVersion is not { } version || _shown.Contains(version) || IsComposing?.Invoke() == true)
        {
            return false;
        }

        return OpenPrompt(version);
    }

    /// <summary>The rail item: opens the window now, whether or not it was shown before. Returns whether it opened.</summary>
    public bool ShowPrompt() => ReadyVersion is { } version && OpenPrompt(version);

    /// <summary>The window could not open (another dialog was up): the version counts as not shown, so it is asked again.</summary>
    public void Defer(string version) => _shown.Remove(version);

    public void Dispose() => _service.StatusChanged -= OnStatusChanged;

    private string? ReadyVersion => IsReady && _service.Status.Version is { Length: > 0 } version ? version : null;

    private bool OpenPrompt(string version)
    {
        if (PromptRequested is not { } handler)
        {
            return false;
        }

        _shown.Add(version);
        handler(this, BuildPrompt(version));
        return true;
    }

    private UpdatePrompt BuildPrompt(string version) => new(
        version,
        "A new version of Copera Mail is available",
        $"Copera Mail {version} is ready. You have {_version}.",
        "What's new",
        ReleaseNotes.Parse(_service.Status.Notes),
        "Restart and Update",
        "Later");

    private void OnStatusChanged(object? sender, EventArgs e)
    {
        Raise(string.Empty);
        TryPrompt();
    }
}
