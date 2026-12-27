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
using GNative.Desktop.Reader;
using GNative.Desktop.Services;
using GNative.Desktop.Settings;
using GNative.Desktop.Shell;
using GNative.Desktop.ViewModels;
using Microsoft.UI.Xaml;
using Windows.System;
using WinRT.Interop;

namespace GNative.App;

public sealed partial class MainWindow
{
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
            // The panel takes the whole reader cell. It must be opaque: whatever sits under the cell (the sample header of
            // --fixtures, or anything left behind the collapsed web view) would otherwise show through its transparent header.
            _panelView.Background = theme.Brush(GnToken.BgSurface);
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

        try
        {
            await RefreshComposerLibraryAsync();
            hub.PreferredAccount = ViewModel.Navigation.Scope.Account ?? ViewModel.SelectedThread?.Row.Key.Account;
            open(hub);
            BringToFront();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Every caller drops the task: without this a failure here would vanish and Compose would do nothing.
            Program.ReportCrash(error);
            ViewModel.ShowToast("Couldn’t open the composer.");
        }
    }

    private void Compose_Click(object sender, RoutedEventArgs e) => ComposeNew();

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
}
