using GNative.Core.Web;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Composer;

public enum AiBarStage
{
    /// <summary>Empty body: "Describe your message".</summary>
    Idle,

    Writing,

    /// <summary>Text in the body: "Describe your change", with the quick actions.</summary>
    Refine,
}

public enum AiFeedback
{
    Up,
    Down,
}

/// <summary>File dialogs, behind an interface so the session can be tested.</summary>
public interface IFilePicker
{
    Task<IReadOnlyList<string>> PickFilesAsync();

    Task<string?> PickImageAsync();
}

/// <summary>
/// What one open composer needs besides its model: the editor, the files behind the attachments and the AI stream (ported from
/// ComposerSession.swift). Everything is called on the UI thread.
/// </summary>
public sealed class ComposerSession : ObservableObject, IDisposable
{
    /// <summary>How long after the last keystroke the draft is saved.</summary>
    public static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(1200);

    private const long MaxInlineImageBytes = 10_000_000;

    private readonly IAiComposeService _ai;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, string> _attachmentPaths = [];
    private CancellationTokenSource? _save;
    private CancellationTokenSource? _aiRun;
    private Task _aiTask = Task.CompletedTask;
    private bool _started;
    private string _lastInstruction = string.Empty;
    private EditorFormatState _format = new();
    private bool _aiNotConfigured;
    private AiBarStage _aiStage = AiBarStage.Idle;
    private string? _aiError;
    private AiFeedback? _aiFeedback;
    private int _aiUndoDepth;
    private int _aiRedoDepth;
    private long _imageBytes;
    private bool _showsFormatBar = true;
    private int _templatesRequest;

    public ComposerSession(ComposerModel model, IComposerEditor editor, IAiComposeService ai, TimeProvider? time = null, IFilePicker? picker = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(ai);
        Model = model;
        Editor = editor;
        Picker = picker;
        _ai = ai;
        _time = time ?? TimeProvider.System;
        editor.Changed += BodyChanged;
        editor.EmptyChanged += empty => Model.BodyIsEmpty = empty;
        editor.FormatChanged += state => Set(ref _format, state, nameof(Format));
        editor.ImageBytesChanged += bytes => Set(ref _imageBytes, bytes, nameof(ImageBytes));
        editor.AiBarRequested += OpenAiBar;
    }

    public ComposerModel Model { get; }

    public IComposerEditor Editor { get; }

    public IFilePicker? Picker { get; }

    public EditorFormatState Format => _format;

    /// <summary>No provider: the bar shows a message with "Set up AI...".</summary>
    public bool AiNotConfigured
    {
        get => _aiNotConfigured;
        set => Set(ref _aiNotConfigured, value);
    }

    public AiBarStage AiStage => _aiStage;

    /// <summary>The message of the last failure, shown in the bar with Retry.</summary>
    public string? AiError => _aiError;

    public AiFeedback? Feedback => _aiFeedback;

    public bool AiCanUndo => _aiUndoDepth > 0;

    public bool AiCanRedo => _aiRedoDepth > 0;

    public long ImageBytes => _imageBytes;

    /// <summary>View, Show Format Bar.</summary>
    public bool ShowsFormatBar
    {
        get => _showsFormatBar;
        set => Set(ref _showsFormatBar, value);
    }

    /// <summary>Edit, Insert Template: the view opens its templates flyout when this changes.</summary>
    public int TemplatesRequest => _templatesRequest;

    public bool IsAiWriting => Model.IsAiWriting;

    /// <summary>The last AI run, to wait for it in tests and when closing.</summary>
    public Task AiTask => _aiTask;

    /// <summary>The last scheduled draft save.</summary>
    public Task SaveTask { get; private set; } = Task.CompletedTask;

    /// <summary>Puts the body and the signature in the editor, once.</summary>
    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        Editor.SetContent(Model.BodyHtml);
        SyncSignature();
        Editor.FocusStart();
        // A composer opened from "Draft with AI" in the reply box comes with the bar already open.
        if (Model.IsAiBarOpen)
        {
            OpenAiBar();
        }
    }

    public void RequestTemplates()
    {
        _templatesRequest++;
        Raise(nameof(TemplatesRequest));
    }

    public void SyncSignature() => Editor.SetSignature(Model.SelectedSignature?.Html ?? string.Empty, dashes: true, beforeQuote: true);

    // MARK: Draft

    private void BodyChanged()
    {
        Model.BodyEdited();
        _save?.Cancel();
        _save?.Dispose();
        var source = _save = new CancellationTokenSource();
        SaveTask = SaveLaterAsync(source.Token);
    }

    private async Task SaveLaterAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(SaveDelay, _time, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await SaveAsync().ConfigureAwait(true);
    }

    public async Task SaveAsync()
    {
        var html = await Editor.HtmlAsync().ConfigureAwait(true);
        var text = await Editor.PlainTextAsync().ConfigureAwait(true);
        Model.RequestSave(html, text);
    }

    public void Stop()
    {
        _save?.Cancel();
        _aiRun?.Cancel();
    }

    public void Dispose()
    {
        Stop();
        _save?.Dispose();
        _aiRun?.Dispose();
    }

    // MARK: Attachments

    public async Task ChooseFilesAsync()
    {
        if (Picker is null)
        {
            return;
        }

        Attach(await Picker.PickFilesAsync().ConfigureAwait(true));
    }

    public async Task ChooseImageAsync()
    {
        if (Picker is null || await Picker.PickImageAsync().ConfigureAwait(true) is not { } path)
        {
            return;
        }

        await InsertImageAsync(path).ConfigureAwait(true);
    }

    public void Attach(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        foreach (var path in paths)
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                continue;
            }

            var attachment = new ComposerAttachment(info.Name, info.Length, MimeTypes.For(info.Name)) { FilePath = info.FullName };
            _attachmentPaths[attachment.Id] = info.FullName;
            Model.AddAttachment(attachment);
        }
    }

    public string? PathFor(string attachmentId) => _attachmentPaths.GetValueOrDefault(attachmentId);

    public void Remove(ComposerAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        _attachmentPaths.Remove(attachment.Id);
        Model.RemoveAttachment(attachment.Id);
    }

    /// <summary>Inserts a small image inline as a data: URL (the editor weighs it).</summary>
    public async Task InsertImageAsync(string path)
    {
        var type = MimeTypes.For(path);
        if (!type.StartsWith("image/", StringComparison.Ordinal) || !File.Exists(path) || new FileInfo(path).Length >= MaxInlineImageBytes)
        {
            return;
        }

        var data = await File.ReadAllBytesAsync(path).ConfigureAwait(true);
        Editor.InsertHtml($"<img src=\"data:{type};base64,{Convert.ToBase64String(data)}\">");
    }

    // MARK: Templates

    public void Insert(ComposerTemplate template)
    {
        var result = Model.ApplyTemplate(template);
        Editor.InsertHtml(result.Html);
    }

    // MARK: AI

    /// <summary>Opens the AI bar (the toolbar button, Ctrl+J, "/" in an empty body). Without a provider it explains and offers "Set up AI...".</summary>
    public void OpenAiBar()
    {
        Model.IsAiBarOpen = true;
        SetError(null);
        _ = CheckAvailabilityAsync();
    }

    private async Task CheckAvailabilityAsync()
    {
        if (await _ai.AvailabilityAsync().ConfigureAwait(true) == AiAvailability.NotConfigured)
        {
            AiNotConfigured = true;
            return;
        }

        await RefreshStageAsync().ConfigureAwait(true);
    }

    public void CloseAiBar()
    {
        StopAi();
        AiNotConfigured = false;
        SetError(null);
        Model.AiPrompt = string.Empty;
        Model.IsAiBarOpen = false;
        Editor.Focus();
        Raise(string.Empty);
    }

    /// <summary>The bar asks for a description while the body is empty, and for a change once there is text to change.</summary>
    private async Task RefreshStageAsync()
    {
        if (Model.IsAiWriting)
        {
            return;
        }

        var text = await Editor.UserTextAsync().ConfigureAwait(true);
        SetStage(text.Trim().Length == 0 ? AiBarStage.Idle : AiBarStage.Refine);
    }

    /// <summary>Return in the bar: a description writes a draft, or changes the text already there.</summary>
    public Task SubmitAiAsync() => Generate(Model.AiPrompt);

    public Task ApplyAsync(AiRefineAction action) => Generate(action.Instruction());

    public Task RetryAiAsync() => Generate(_lastInstruction);

    private Task Generate(string raw)
    {
        var instruction = raw.Trim();
        if (Model.IsAiWriting)
        {
            return _aiTask;
        }

        _aiRun?.Cancel();
        _aiRun?.Dispose();
        var source = _aiRun = new CancellationTokenSource();
        SetError(null);
        AiNotConfigured = false;
        _aiFeedback = null;
        _lastInstruction = instruction;
        Model.AiDidStart();
        SetStage(AiBarStage.Writing);
        var context = Model.Mode.IsReply() ? Model.Source?.PlainText : null;
        var sender = Model.From.Name;
        _aiTask = RunAiAsync(instruction, context, sender, source.Token);
        return _aiTask;
    }

    private async Task RunAiAsync(string instruction, string? context, string sender, CancellationToken token)
    {
        try
        {
            if (await _ai.AvailabilityAsync(token).ConfigureAwait(true) == AiAvailability.NotConfigured)
            {
                AiNotConfigured = true;
                await RefreshAfterFinishAsync().ConfigureAwait(true);
                return;
            }

            var existing = (await Editor.UserTextAsync().ConfigureAwait(true)).Trim();
            var refining = existing.Length > 0;
            // A new message needs a description; a reply can do without one.
            if (!refining && instruction.Length == 0 && context is null)
            {
                SetStage(AiBarStage.Idle);
                return;
            }

            var original = await Editor.AiBeginAsync(refining).ConfigureAwait(true);
            if (token.IsCancellationRequested)
            {
                Editor.AiDraftCancel();
                return;
            }

            var stream = refining
                ? _ai.RefineAsync(new AiRefineRequest(original, instruction.Length == 0 ? AiRefineAction.Polish.Instruction() : instruction) { ReplyContext = context, SenderName = sender }, token)
                : _ai.DraftAsync(new AiDraftRequest(instruction) { Subject = Model.Subject, Recipients = Model.To, ReplyContext = context, SenderName = sender }, token);
            try
            {
                await foreach (var chunk in stream.WithCancellation(token).ConfigureAwait(true))
                {
                    Editor.AiDraftChunk(chunk);
                }
            }
            catch (OperationCanceledException)
            {
                Editor.AiDraftCancel();
                return;
            }
            catch (AiComposeException exception)
            {
                Editor.AiDraftCancel();
                if (exception.NotConfigured)
                {
                    AiNotConfigured = true;
                }
                else
                {
                    SetError("Couldn’t write the draft.");
                }

                await RefreshAfterFinishAsync().ConfigureAwait(true);
                return;
            }

            if (await Editor.AiDraftFinishAsync().ConfigureAwait(true))
            {
                _aiUndoDepth++;
                _aiRedoDepth = 0;
                Model.AiPrompt = string.Empty;
                SetStage(AiBarStage.Refine);
            }
            else
            {
                // The provider ended without a word.
                SetError("The AI didn’t write anything.");
                await RefreshAfterFinishAsync().ConfigureAwait(true);
            }
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                Model.AiDidFinish();
            }
        }
    }

    private async Task RefreshAfterFinishAsync()
    {
        var text = await Editor.UserTextAsync().ConfigureAwait(true);
        SetStage(text.Trim().Length == 0 ? AiBarStage.Idle : AiBarStage.Refine);
    }

    /// <summary>Stop: whatever the AI had written is dropped and the body is as it was.</summary>
    public void StopAi()
    {
        if (!Model.IsAiWriting)
        {
            return;
        }

        _aiRun?.Cancel();
        Editor.AiDraftCancel();
        Model.AiDidFinish();
        _ = RefreshStageAsync();
    }

    public async Task UndoAiAsync()
    {
        if (await Editor.AiUndoAsync().ConfigureAwait(true))
        {
            _aiUndoDepth--;
            _aiRedoDepth++;
        }
        else
        {
            _aiUndoDepth = 0;
            _aiRedoDepth = 0;
        }

        await RefreshStageAsync().ConfigureAwait(true);
        Raise(string.Empty);
    }

    public async Task RedoAiAsync()
    {
        if (await Editor.AiRedoAsync().ConfigureAwait(true))
        {
            _aiRedoDepth--;
            _aiUndoDepth++;
        }
        else
        {
            _aiUndoDepth = 0;
            _aiRedoDepth = 0;
        }

        await RefreshStageAsync().ConfigureAwait(true);
        Raise(string.Empty);
    }

    /// <summary>Thumbs up or down on the last result; the choice stays on this device (no telemetry). Choosing it again clears it.</summary>
    public void Rate(AiFeedback value)
    {
        _aiFeedback = _aiFeedback == value ? null : value;
        Raise(nameof(Feedback));
    }

    public void DismissAiMessage()
    {
        AiNotConfigured = false;
        SetError(null);
    }

    private void SetStage(AiBarStage stage)
    {
        _aiStage = stage;
        Raise(string.Empty);
    }

    private void SetError(string? error)
    {
        _aiError = error;
        Raise(nameof(AiError));
    }
}

/// <summary>The few media types the composer needs for files it picks.</summary>
internal static class MimeTypes
{
    public static string For(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".pdf" => "application/pdf",
        ".txt" => "text/plain",
        ".csv" => "text/csv",
        ".html" or ".htm" => "text/html",
        ".zip" => "application/zip",
        ".json" => "application/json",
        ".doc" => "application/msword",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xls" => "application/vnd.ms-excel",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".ppt" => "application/vnd.ms-powerpoint",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ".mp3" => "audio/mpeg",
        ".mp4" => "video/mp4",
        _ => "application/octet-stream",
    };
}
