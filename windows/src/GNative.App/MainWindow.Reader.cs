using GNative.App.Composer;
using GNative.App.Reader;
using GNative.App.Settings;
using GNative.App.Shell;
using GNative.App.Theming;
using GNative.App.Web;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Preferences;
using GNative.Core.Web;
using GNative.Desktop.Composer;
using GNative.Desktop.Reader;
using GNative.Desktop.Services;
using GNative.Desktop.Settings;
using GNative.Desktop.Shell;
using GNative.Desktop.ViewModels;
using Microsoft.UI.Xaml;
using Windows.System;
using WinRT.Interop;

namespace GNative.App;

/// <summary>
/// The reading and writing half of the live main window: the conversation in the reader pane, the composer as a panel or a window,
/// the reader's intents (reply, forward, attachments, unsubscribe, summary) and the commands of the menus for them.
/// The view models and the services hold the logic; this file wires the two views to them (HANDOFF sections 4 and 5).
/// </summary>
public sealed partial class MainWindow
{
    private const string DownloadsFolder = "Downloads";

    private static readonly HttpClient UnsubscribeHttp = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly HashSet<Guid> _composerWindows = [];
    private readonly string _attachmentTemp = Path.Combine(Path.GetTempPath(), "gnative-attachments-" + Guid.NewGuid().ToString("N"));
    private ConversationViewModel? _reader;
    private ConversationView? _readerView;
    private ComposerHub? _hub;
    private ComposerSurfaces? _surfaces;
    private ComposerView? _panelView;
    private ThemeBinder? _readerTheme;
    private AutoReadController? _autoRead;
    private CancellationTokenSource? _summaryCancel;

    private void InitializeReader(LiveApp live)
    {
        // The live app shows the conversation itself; the sample header belongs to --fixtures.
        if (ReaderPlaceholder.Parent is Microsoft.UI.Xaml.Controls.Panel parent)
        {
            parent.Children.Remove(ReaderPlaceholder);
        }

        var services = live.Reader;
        var preferences = live.Preferences;
        _reader = new ConversationViewModel(services.Conversations, TimeZoneInfo.Local, trustedSenders: services.TrustedSenders)
        {
            ReadingPreferences = () =>
            {
                var reading = preferences.App.Reading;
                return new ReadingOptions(reading.PreventRemoteImages, reading.ShowTrackerCount, reading.PreventTracking);
            },
            SuggestionLoader = async (content, previous) => await services.Ai.SuggestionsAsync(ThreadText.Of(content), previous),
            OnIntent = HandleReaderIntent,
        };
        ApplyReaderPreferences(preferences.App);
        preferences.Changed += change =>
        {
            if (change.Panel is PreferencePanel.Reading or PreferencePanel.Appearance or PreferencePanel.Writing)
            {
                DispatcherQueue.TryEnqueue(() => ApplyReaderPreferences(preferences.App));
            }
        };

        _readerView = new ConversationView(_reader)
        {
            TintFor = account => live.Colors.Tint(account) ?? live.Colors.EnsureTint(account),
            FromOptions = () => [.. ViewModel.RailAccounts.Select(account => new ReplyFromOption(account.Id, account.Name, live.Colors.Tint(account.Id) ?? live.Colors.EnsureTint(account.Id)))],
        };
        _readerView.Router.OpenSettingsForAi = () => OpenSettings(null, AppPane.Ai);
        _readerView.Router.PreviewAttachment = (messageId, partId) => _ = OpenAttachmentAsync(messageId, partId);
        ReaderHost.Children.Add(_readerView);

        _readerTheme = new ThemeBinder(ThemeResources.ThemeOf(Root.ActualTheme));
        Root.ActualThemeChanged += (_, _) => _readerTheme.Refresh(ThemeResources.ThemeOf(Root.ActualTheme));

        _autoRead = new AutoReadController(
            () => ViewModel.SelectedThread?.Row.Key,
            key => ViewModel.SelectedThread is { } open && open.Row.Key == key ? open.Row.IsUnread : null,
            keys => _ = ViewModel.ActAsync(ThreadAction.MarkRead, keys))
        {
            IsAppActive = () => _shell?.IsAppActive ?? true,
        };
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.SelectedThread))
            {
                ShowSelectedConversation();
            }
        };

        InitializeComposer(live);
        UpdateReaderHost();
    }

    private void ApplyReaderPreferences(AppPreferences app)
    {
        if (_reader is null)
        {
            return;
        }

        _reader.DarkMode = app.Reading.MessageDarkMode;
        _reader.BaseZoom = TextSizeModel.Scale(app.Appearance.TextSize);
        if (_autoRead is { } auto)
        {
            auto.Policy = app.Reading.MarkRead;
            auto.Delay = TimeSpan.FromSeconds(Math.Max(0, app.Reading.MarkReadDelaySeconds));
        }
    }

    private void ShowSelectedConversation()
    {
        if (_reader is null)
        {
            return;
        }

        var key = ViewModel.SelectedThread?.Row.Key;
        _reader.Show(key);
        if (_autoRead is { } auto)
        {
            ApplyReaderPreferences(_live!.Preferences.App);
            auto.FocusChanged();
        }

        UpdateReaderHost();
    }

    /// <summary>The reader pane shows a conversation or the composer panel; with neither it shows "Select a conversation".</summary>
    private void UpdateReaderHost()
    {
        ReaderHost.Visibility = ViewModel.HasSelection || _panelView is not null ? Visibility.Visible : Visibility.Collapsed;
        if (_readerView is not null)
        {
            _readerView.Visibility = _panelView is null ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void DisposeReader()
    {
        _summaryCancel?.Cancel();
        _autoRead = null;
        _reader?.Dispose();
        _hub?.Dispose();
        try
        {
            if (Directory.Exists(_attachmentTemp))
            {
                Directory.Delete(_attachmentTemp, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The system clears the temp folder later; an open file keeps it.
        }
    }

    // Composer

    private void InitializeComposer(LiveApp live)
    {
        var services = live.Reader;
        _surfaces = new ComposerSurfaces(services.Ai, () => WindowNative.GetWindowHandle(this));
        _hub = new ComposerHub(new HubToasts(this), services.Ai, _surfaces.CreateSession, zone: TimeZoneInfo.Local);
        _hub.Attach(services.Backend, services.Ai, () => TimeSpan.FromSeconds((int)live.Preferences.App.Writing.UndoSend));
        _hub.PropertyChanged += (_, args) =>
        {
            switch (args.PropertyName)
            {
                case nameof(ComposerHub.Panel):
                    RenderComposerPanel();
                    break;
                case nameof(ComposerHub.Windows):
                    OpenComposerWindows();
                    break;
                default:
                    break;
            }
        };
        live.Services.SendUpdated += update => DispatcherQueue.TryEnqueue(() =>
        {
            var send = update.Update;
            Func<Task>? retry = send.Phase is GNative.Core.Sync.SendPhase.Failed ? () => live.Services.SendNowAsync(update.Account, send.SendId) : null;
            _hub?.SendUpdated(send.SendId, SendPhaseMap.Of(send.Phase), update.Account, retry);
        });
        _ = RefreshComposerLibraryAsync();
    }

    /// <summary>The senders, signatures and templates are read again before a message opens, so a new account or signature counts at once.</summary>
    private async Task RefreshComposerLibraryAsync()
    {
        if (_live is not { } live || _hub is not { } hub)
        {
            return;
        }

        var senders = await LiveContacts.SendersAsync(live.Services);
        var signatures = await live.Services.Store.GetSignaturesAsync();
        var templates = await live.Services.Store.GetTemplatesAsync();
        var perAccount = new Dictionary<AccountId, IReadOnlyList<ComposerSignature>>();
        var defaults = new Dictionary<AccountId, string>();
        foreach (var account in live.Services.OrderedAccounts())
        {
            perAccount[account.Id] = [.. signatures.Select(signature => new ComposerSignature(signature.Id, signature.Name, signature.BodyHtml))];
            if (live.Preferences.Account(account.Id).NewMessageSignatureId is { Length: > 0 } preferred)
            {
                defaults[account.Id] = preferred;
            }
        }

        hub.SetSenders(senders);
        hub.Signatures = perAccount;
        hub.DefaultSignatures = defaults;
        hub.Templates = [.. templates.Select(template => new ComposerTemplate(template.Id, template.Name, template.Subject, template.BodyHtml))];
    }

    private ComposerHostActions HostActionsFor(ComposerModel model) => new()
    {
        OpenAiSettings = () => OpenSettings(null, AppPane.Ai),
        TintOf = () => _live!.Colors.Tint(model.AccountId) ?? _live.Colors.EnsureTint(model.AccountId),
        Contacts = _live!.Reader.Contacts,
    };

    private void RenderComposerPanel()
    {
        if (_panelView is { } old)
        {
            ReaderHost.Children.Remove(old);
            _panelView = null;
        }

        if (_hub?.Panel is { } panel && _surfaces is { } surfaces && _readerTheme is { } theme)
        {
            _panelView = surfaces.CreateView(_hub, panel, HostActionsFor(panel), theme);
            ReaderHost.Children.Add(_panelView);
        }

        UpdateReaderHost();
    }

    private void OpenComposerWindows()
    {
        if (_hub is not { } hub || _surfaces is not { } surfaces)
        {
            return;
        }

        _ = _composerWindows.RemoveWhere(id => !hub.Windows.ContainsKey(id));
        foreach (var model in hub.Windows.Values.Where(model => _composerWindows.Add(model.Id)).ToList())
        {
            _ = surfaces.OpenWindow(hub, model, HostActionsFor(model));
        }
    }

    private async Task ComposeAsync(Action<ComposerHub> open)
    {
        if (_hub is not { } hub)
        {
            return;
        }

        await RefreshComposerLibraryAsync();
        hub.PreferredAccount = ViewModel.Navigation.Scope.Account ?? ViewModel.SelectedThread?.Row.Key.Account;
        open(hub);
        BringToFront();
    }

    private void ComposeNew(IReadOnlyList<EmailAddress>? to = null) => _ = ComposeAsync(hub => hub.Compose(to));

    private void ComposeMailto(MailtoDraft draft) => _ = ComposeAsync(hub =>
    {
        hub.Compose([.. draft.To.Select(address => new EmailAddress(address))]);
        if (hub.Panel is not { } model)
        {
            return;
        }

        foreach (var (field, addresses) in new[] { (RecipientField.Cc, draft.Cc), (RecipientField.Bcc, draft.Bcc) })
        {
            foreach (var address in addresses)
            {
                model.AddRecipient(new EmailAddress(address), field);
            }

            model.ShowsCc |= field == RecipientField.Cc && addresses.Count > 0;
            model.ShowsBcc |= field == RecipientField.Bcc && addresses.Count > 0;
        }

        if (draft.Subject.Length > 0)
        {
            model.Subject = draft.Subject;
        }

        if (draft.Body.Length > 0)
        {
            model.BodyHtml = ComposerHub.Paragraphs(draft.Body) + model.BodyHtml;
        }
    });

    private void ComposeInWindow() => _ = ComposeAsync(hub => hub.NewWindowModel());

    private static ReplySource SourceOf(ConversationContent content, ConversationMessage message)
    {
        static EmailAddress Address(ConversationParticipant person) => new(person.Email, person.Name.Length == 0 ? null : person.Name);

        return new ReplySource(content.Key, message.Id, Address(message.Sender), content.Subject, message.Date)
        {
            To = [.. message.To.Select(Address)],
            Cc = [.. message.Cc.Select(Address)],
            Html = message.Html is null ? null : message.Html + (message.QuotedHtml ?? string.Empty),
            PlainText = message.QuotedText is { Length: > 0 } quoted ? message.PlainText + "\n" + quoted : message.PlainText,
        };
    }

    private void StartReply(ConversationContent content, string messageId, ComposerMode mode)
    {
        var message = content.Messages.FirstOrDefault(candidate => candidate.Id == messageId) ?? LastOf(content);
        if (message is null)
        {
            return;
        }

        var source = SourceOf(content, message);
        _ = ComposeAsync(hub => hub.Compose(mode, source));
    }

    private static ConversationMessage? LastOf(ConversationContent? content) => content?.Messages is [.., { } last] ? last : null;

    private static string? LastMessageId(ConversationViewModel? reader) => LastOf(reader?.Content)?.Id;

    // The reader's intents

    private void HandleReaderIntent(ConversationIntent intent)
    {
        if (_live is not { } live || _reader is not { } reader)
        {
            return;
        }

        switch (intent)
        {
            case ConversationIntent.Reply reply when reader.Content is { } content:
                StartReply(content, reply.MessageId, ComposerMode.Reply);
                break;
            case ConversationIntent.ReplyAll replyAll when reader.Content is { } content:
                StartReply(content, replyAll.MessageId, ComposerMode.ReplyAll);
                break;
            case ConversationIntent.Forward forward when reader.Content is { } content:
                StartReply(content, forward.MessageId, ComposerMode.Forward);
                break;
            case ConversationIntent.SetStarred star:
                _ = ViewModel.ActAsync(star.Starred ? ThreadAction.Star : ThreadAction.Unstar, [star.Key]);
                break;
            case ConversationIntent.MarkUnreadFromHere unread:
                _ = ViewModel.ActAsync(ThreadAction.MarkUnread, [unread.Key]);
                break;
            case ConversationIntent.TrashMessage trash:
                _ = ViewModel.ActAsync(ThreadAction.Trash, [trash.Key]);
                break;
            case ConversationIntent.Unsnooze unsnooze:
                _ = ViewModel.ActAsync(new ThreadAction(ThreadActionKind.Unsnooze), [unsnooze.Key]);
                break;
            case ConversationIntent.ShowOriginal original:
                _ = ShowOriginalAsync(original);
                break;
            case ConversationIntent.PrintMessage when reader.Content is { } content:
                _ = ConversationPrinter.PrintAsync(content, TimeZoneInfo.Local);
                break;
            case ConversationIntent.DownloadAttachments download:
                _ = DownloadAttachmentsAsync(download);
                break;
            case ConversationIntent.SaveAttachment save:
                _ = SaveAttachmentAsync(save);
                break;
            case ConversationIntent.OpenAttachment open:
                _ = OpenAttachmentAsync(open.MessageId, open.AttachmentId);
                break;
            case ConversationIntent.SendReply send:
                _ = SendQuickReplyAsync(send);
                break;
            case ConversationIntent.PopOutReply pop when reader.Content is { } content && LastOf(content) is { } last:
                var popSource = SourceOf(content, last);
                _ = ComposeAsync(hub => hub.NewWindowModel(reader.ReplyAllSelected ? ComposerMode.ReplyAll : ComposerMode.Reply, popSource, pop.Text));
                reader.ReplyText = string.Empty;
                break;
            case ConversationIntent.DraftWithAI:
                _ = ComposeAsync(hub => hub.DraftReply(reader));
                break;
            case ConversationIntent.MoreIdeas:
                reader.RefreshSuggestions(more: true);
                break;
            case ConversationIntent.Summarize:
                _ = SummarizeAsync(live);
                break;
            case ConversationIntent.ComposeTo compose:
                ComposeNew([new EmailAddress(compose.Address)]);
                break;
            case ConversationIntent.Unsubscribe unsubscribe:
                _ = UnsubscribeAsync(unsubscribe);
                break;
            case ConversationIntent.CopyCode code:
                CopyToClipboard(code.Code);
                ViewModel.ShowToast("Code copied.");
                break;
            case ConversationIntent.OpenSignInLink link when link.Url.Scheme is "https" or "http":
                ExternalLauncher.Open(link.Url.AbsoluteUri);
                break;
            default:
                break;
        }
    }

    private async Task SendQuickReplyAsync(ConversationIntent.SendReply send)
    {
        if (_hub is not { } hub || _reader is not { } reader)
        {
            return;
        }

        var sent = await hub.SendQuickReplyAsync(send.Text, send.FromAccount, reader);
        reader.ReplyDidFinish(sent);
    }

    private async Task SummarizeAsync(LiveApp live)
    {
        if (_reader is not { Content: { } content } reader)
        {
            return;
        }

        _summaryCancel?.Cancel();
        _summaryCancel = new CancellationTokenSource();
        var token = _summaryCancel.Token;
        reader.SetSummary(new SummaryState.Loading());
        var outcome = await live.Reader.Ai.SummaryAsync(
            ThreadText.Of(content),
            text => DispatcherQueue.TryEnqueue(() =>
            {
                if (!token.IsCancellationRequested && reader.CurrentKey == content.Key)
                {
                    reader.SetSummary(new SummaryState.Text(text));
                }
            }),
            token);
        if (token.IsCancellationRequested || reader.CurrentKey != content.Key)
        {
            return;
        }

        reader.SetSummary(outcome switch
        {
            { Text: { } text } => new SummaryState.Text(text),
            { NotConfigured: true } => new SummaryState.NeedsSetup(),
            _ => new SummaryState.Failed(),
        });
    }

    private async Task UnsubscribeAsync(ConversationIntent.Unsubscribe request)
    {
        if (_reader?.Message(request.MessageId)?.Unsubscribe is not { } how)
        {
            ViewModel.ShowToast("This message has no unsubscribe link.");
            return;
        }

        switch (how)
        {
            case ConversationUnsubscribe.OneClick oneClick:
                var done = await OneClickUnsubscribe.PostAsync(UnsubscribeHttp, oneClick.Url);
                ViewModel.ShowToast(done ? "Unsubscribed." : "Couldn’t unsubscribe. Try again.");
                break;
            case ConversationUnsubscribe.WebPage page when page.Url.Scheme is "https" or "http":
                ExternalLauncher.Open(page.Url.AbsoluteUri);
                break;
            case ConversationUnsubscribe.Mailto mail:
                ComposeNew([new EmailAddress(mail.Address)]);
                break;
            default:
                break;
        }
    }

    // Attachments and the raw source

    private async Task<(string Name, byte[] Data)?> AttachmentOfAsync(string messageId, string partId)
    {
        if (_live is not { } live || _reader?.CurrentKey is not { } key)
        {
            return null;
        }

        var stored = await live.Services.Store.GetMessageAsync(key.Account, messageId);
        var part = stored?.Attachments.FirstOrDefault(attachment => attachment.PartId == partId);
        if (part?.AttachmentId is not { } attachmentId)
        {
            return null;
        }

        try
        {
            return (AttachmentFiles.SafeName(part.Filename), await live.Services.AttachmentDataAsync(key.Account, messageId, partId, attachmentId));
        }
        catch (Exception error) when (error is AppServicesException or HttpRequestException or IOException or GNative.Core.Gmail.GmailException)
        {
            ViewModel.ShowToast("Couldn’t download the attachment. Check your connection.");
            return null;
        }
    }

    private static string DownloadsPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), DownloadsFolder);

    private async Task DownloadAttachmentsAsync(ConversationIntent.DownloadAttachments request)
    {
        if (_reader?.Message(request.MessageId) is not { } message)
        {
            return;
        }

        var folder = DownloadsPath();
        _ = Directory.CreateDirectory(folder);
        var saved = 0;
        foreach (var attachment in message.Attachments)
        {
            if (await AttachmentOfAsync(request.MessageId, attachment.Id) is { } file)
            {
                await File.WriteAllBytesAsync(AttachmentFiles.UniquePath(folder, file.Name), file.Data);
                saved++;
            }
        }

        ViewModel.ShowToast(saved == 0 ? "Nothing to save." : $"Saved {saved} attachment{(saved == 1 ? string.Empty : "s")} to Downloads.");
    }

    private async Task SaveAttachmentAsync(ConversationIntent.SaveAttachment request)
    {
        if (await AttachmentOfAsync(request.MessageId, request.AttachmentId) is not { } file)
        {
            return;
        }

        var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(file.Name) };
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var extension = Path.GetExtension(file.Name);
        picker.FileTypeChoices.Add(extension.Length == 0 ? "File" : extension.TrimStart('.').ToUpperInvariant() + " file", [extension.Length == 0 ? "." : extension]);
        if (await picker.PickSaveFileAsync() is { } target)
        {
            await File.WriteAllBytesAsync(target.Path, file.Data);
            ViewModel.ShowToast("Attachment saved.");
        }
    }

    /// <summary>Opens an attachment from a temporary copy. Programs and scripts are saved to Downloads and shown in Explorer, never run.</summary>
    private async Task OpenAttachmentAsync(string messageId, string partId)
    {
        if (await AttachmentOfAsync(messageId, partId) is not { } file)
        {
            return;
        }

        if (AttachmentFiles.IsRisky(file.Name))
        {
            var folder = DownloadsPath();
            _ = Directory.CreateDirectory(folder);
            var target = AttachmentFiles.UniquePath(folder, file.Name);
            await File.WriteAllBytesAsync(target, file.Data);
            RevealInExplorer(target);
            ViewModel.ShowToast("Saved to Downloads. It is not opened because it can run code.");
            return;
        }

        var directory = Path.Combine(_attachmentTemp, Guid.NewGuid().ToString("N"));
        _ = Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, file.Name);
        await File.WriteAllBytesAsync(path, file.Data);
        _ = await Launcher.LaunchFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(path));
    }

    private static void RevealInExplorer(string path)
    {
        var start = new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        start.ArgumentList.Add("/select,");
        start.ArgumentList.Add(path);
        using var process = System.Diagnostics.Process.Start(start);
    }

    private async Task ShowOriginalAsync(ConversationIntent.ShowOriginal request)
    {
        if (_live is not { } live)
        {
            return;
        }

        try
        {
            var raw = await live.Services.RawMessageAsync(request.Key.Account, request.MessageId);
            new RawSourceWindow(System.Text.Encoding.UTF8.GetString(raw), Root.ActualTheme).Activate();
        }
        catch (Exception error) when (error is AppServicesException or HttpRequestException or IOException or GNative.Core.Gmail.GmailException)
        {
            ViewModel.ShowToast("Couldn’t load the original message.");
        }
    }

    // Commands

    private void RegisterReaderCommands(MenuCommandCenter center, ShellHost shell)
    {
        bool HasConversation() => _reader?.Content is not null;
        center.Register(AppCommand.NewMessage, () => ComposeNew());
        center.Register(AppCommand.NewMessageInWindow, ComposeInWindow);
        center.Register(AppCommand.Reply, () => ReplyToLast(ComposerMode.Reply), HasConversation);
        center.Register(AppCommand.ReplyAll, () => ReplyToLast(ComposerMode.ReplyAll), HasConversation);
        center.Register(AppCommand.Forward, () => ReplyToLast(ComposerMode.Forward), HasConversation);
        shell.ComposeRequested += draft => DispatcherQueue.TryEnqueue(() => ComposeMailto(draft));
    }

    private void ReplyToLast(ComposerMode mode)
    {
        if (_reader?.Content is { } content && LastMessageId(_reader) is { } id)
        {
            StartReply(content, id, mode);
        }
    }

    /// <summary>Shows what the composer reports (sending, scheduled, undo) in the window's toast.</summary>
    private sealed class HubToasts(MainWindow window) : IComposerToasts
    {
        public void Show(ComposerToast toast, Action? action = null) =>
            window.DispatcherQueue.TryEnqueue(() => window.ViewModel.ShowToast(
                toast.Message,
                toast.ActionTitle,
                action is null ? null : () =>
                {
                    action();
                    return Task.CompletedTask;
                },
                (int)Math.Ceiling((toast.Duration ?? TimeSpan.FromSeconds(4)).TotalSeconds)));
    }
}
