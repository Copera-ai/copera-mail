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
using GNative.Desktop.Design;
using GNative.Desktop.Mail;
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
    private readonly string _attachmentTemp = Path.Combine(Path.GetTempPath(), "copera-mail-attachments-" + Guid.NewGuid().ToString("N"));
    private ConversationViewModel? _reader;
    private ConversationView? _readerView;
    private ComposerHub? _hub;
    private Dictionary<AccountId, IReadOnlyList<EmailAddress>> _aliasCache = [];
    private CancellationTokenSource? _aliasWatch;
    private ComposerSurfaces? _surfaces;
    private ComposerView? _panelView;
    private ThemeBinder? _readerTheme;
    private AutoReadController? _autoRead;
    private ConversationOpener? _opener;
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
            // The pane asks for a colour with no account too (nothing open): that gets the first palette colour and is never stored.
            TintFor = account => account.Value is null ? AccountPalette.Entries[0].Tint : live.Colors.Tint(account) ?? live.Colors.EnsureTint(account),
            FromOptions = () => [.. ViewModel.RailAccounts.SelectMany(account => ReplyFromOptionsOf(live, account))],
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
        _opener = new ConversationOpener(_reader, _autoRead);
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.SelectedThread))
            {
                ShowSelectedConversation();
            }
        };

        InitializeComposer(live);
        _aliasWatch = new CancellationTokenSource();
        _ = UiTasks.RunAsync(() => WatchAliasesAsync(live, _aliasWatch.Token));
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

        // Preferences first: the mark-as-read policy applies to the conversation being opened.
        if (_autoRead is not null)
        {
            ApplyReaderPreferences(_live!.Preferences.App);
        }

        // By stable id: a list refresh that leaves the open row out for a moment (SelectedThread null) must not clear the reader.
        _ = _opener?.Selected(ViewModel.Navigation.SelectedThread);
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
        _aliasWatch?.Cancel();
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

    /// <summary>The account's own address, then one entry per alias (from the cache <see cref="WatchAliasesAsync"/> keeps current).</summary>
    private IEnumerable<ReplyFromOption> ReplyFromOptionsOf(LiveApp live, RailAccount account)
    {
        var tint = live.Colors.Tint(account.Id) ?? live.Colors.EnsureTint(account.Id);
        yield return new ReplyFromOption(account.Id, account.Name, tint);
        if (_aliasCache.TryGetValue(account.Id, out var aliases))
        {
            foreach (var alias in aliases)
            {
                yield return new ReplyFromOption(account.Id, alias.Name ?? alias.Email, tint, alias.Email);
            }
        }
    }

    /// <summary>Loads every account's aliases and again whenever the stores publish a change (Settings saves publish one), then redraws the reply box.</summary>
    private async Task WatchAliasesAsync(LiveApp live, CancellationToken cancellation)
    {
        try
        {
            await RefreshAliasesAsync(live);
            await foreach (var _ in live.Services.Hub.StreamAsync(cancellation))
            {
                await RefreshAliasesAsync(live);
            }
        }
        catch (OperationCanceledException)
        {
            // The window is closing.
        }
    }

    private async Task RefreshAliasesAsync(LiveApp live)
    {
        var next = new Dictionary<AccountId, IReadOnlyList<EmailAddress>>();
        foreach (var account in live.Services.OrderedAccounts())
        {
            next[account.Id] = await live.Services.AliasesAsync(account.Id);
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            var same = next.Count == _aliasCache.Count
                && next.All(pair => _aliasCache.TryGetValue(pair.Key, out var known) && known.SequenceEqual(pair.Value));
            if (!same)
            {
                _aliasCache = next;
                _readerView?.Refresh();
            }
        });
    }

    private async Task SendQuickReplyAsync(ConversationIntent.SendReply send)
    {
        if (_hub is not { } hub || _reader is not { } reader)
        {
            return;
        }

        var sent = await hub.SendQuickReplyAsync(send.Text, send.FromAccount, reader, send.FromAddress);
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
        if (part is null)
        {
            return null;
        }

        try
        {
            return (AttachmentFiles.SafeName(part.Filename), await live.Services.AttachmentDataAsync(key.Account, messageId, partId));
        }
        catch (Exception error) when (error is AppServicesException or HttpRequestException or IOException or GNative.Core.Imap.ImapException or GNative.Core.Smtp.SmtpException or GNative.Core.Sync.SyncException)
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

    /// <summary>A fictitious message (example.com, documentation IPs) for the fixture mailbox.</summary>
    private const string FixtureOriginal =
        "Delivered-To: lia@example.org\r\n"
        + "Received: by 2002:a05:6000:1 with SMTP id x1;\r\n        Sun, 27 Dec 2026 08:30:03 -0800 (PST)\r\n"
        + "Authentication-Results: mx.google.com;\r\n       dkim=pass header.i=@example.com header.s=sel1 header.b=abc123;\r\n"
        + "       spf=pass (google.com: domain of bounce@example.com designates 192.0.2.41 as permitted sender) smtp.mailfrom=bounce@example.com;\r\n"
        + "       dmarc=pass (p=REJECT sp=REJECT dis=NONE) header.from=example.com\r\n"
        + "Date: Sun, 27 Dec 2026 08:30:00 -0800\r\n"
        + "From: Ana Example <ana@example.com>\r\n"
        + "To: Lia Example <lia@example.org>\r\n"
        + "Subject: Quarterly report\r\n"
        + "Message-ID: <abc.123@mail.example.com>\r\n"
        + "MIME-Version: 1.0\r\n"
        + "Content-Type: text/plain; charset=UTF-8\r\n\r\n"
        + "Hello Lia,\r\n\r\nThe quarterly report is ready.\r\n";

    /// <summary><c>--show-original</c> (screenshots): the Show Original window for a fictitious message, with no Gmail behind it.</summary>
    private void OpenFixtureOriginal() =>
        new RawSourceWindow(System.Text.Encoding.UTF8.GetBytes(FixtureOriginal), Root.ActualTheme, text => ViewModel.ShowToast(text)).Activate();

    private async Task ShowOriginalAsync(ConversationIntent.ShowOriginal request)
    {
        if (_live is not { } live)
        {
            return;
        }

        try
        {
            var raw = await live.Services.RawMessageAsync(request.Key.Account, request.MessageId);
            new RawSourceWindow(raw, Root.ActualTheme, text => ViewModel.ShowToast(text)).Activate();
        }
        catch (Exception error) when (error is AppServicesException or HttpRequestException or IOException or GNative.Core.Imap.ImapException or GNative.Core.Smtp.SmtpException or GNative.Core.Sync.SyncException)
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
        center.Register(AppCommand.RawSource, ShowOriginalOfLast, HasConversation);
        shell.ComposeRequested += draft => DispatcherQueue.TryEnqueue(() => ComposeMailto(draft));
    }

    /// <summary>View, Show Original (Ctrl+Alt+U): the latest message of the open conversation, through the same path as the message's own menu.</summary>
    private void ShowOriginalOfLast()
    {
        if (_reader?.Content is { } content && LastMessageId(_reader) is { } id)
        {
            _ = ShowOriginalAsync(new ConversationIntent.ShowOriginal(content.Key, id));
        }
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
