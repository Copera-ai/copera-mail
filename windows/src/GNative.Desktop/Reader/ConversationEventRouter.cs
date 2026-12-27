using GNative.Core.Mail;
using GNative.Core.Web;

namespace GNative.Desktop.Reader;

/// <summary>
/// Applies the messages of the conversation page to the view model. Things that need the window or the system (opening a
/// browser, previewing an image, the keys the page forwards) leave through the callbacks.
/// </summary>
public sealed class ConversationEventRouter
{
    private readonly ConversationViewModel _model;

    public ConversationEventRouter(ConversationViewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
    }

    /// <summary>A web link the user clicked: open it in the default browser.</summary>
    public Action<string> OpenExternal { get; set; } = static _ => { };

    /// <summary>An image attachment to preview (message id, attachment id).</summary>
    public Action<string, string> PreviewAttachment { get; set; } = static (_, _) => { };

    public Action<ForwardedKey> ForwardedKey { get; set; } = static _ => { };

    public Action OpenSettingsForAi { get; set; } = static () => { };

    /// <summary>The page finished loading and wants its first state.</summary>
    public Action PageReady { get; set; } = static () => { };

    public void Handle(PageEvent pageEvent)
    {
        ArgumentNullException.ThrowIfNull(pageEvent);
        var key = _model.CurrentKey;
        switch (pageEvent)
        {
            case PageEvent.Ready:
                PageReady();
                break;
            case PageEvent.ToggleOpen e:
                _model.ToggleOpen(e.Id);
                break;
            case PageEvent.ToggleDetails e:
                _model.ToggleDetails(e.Id);
                break;
            case PageEvent.ToggleQuote e:
                _model.ToggleQuote(e.Id);
                break;
            case PageEvent.ExpandEarlier:
                _model.ExpandEarlier();
                break;
            case PageEvent.ToggleStar e:
                _model.ToggleStar(e.Id);
                break;
            case PageEvent.Reply e:
                _model.Reply(e.Id, e.All);
                break;
            case PageEvent.Forward e:
                _model.Forward(e.Id);
                break;
            case PageEvent.MessageAction e when key is { } thread:
                MessageAction(thread, e);
                break;
            case PageEvent.LoadImages e:
                _model.LoadImages(e.Id);
                break;
            case PageEvent.OpenDraft e:
                _model.OpenDraft(e.Id);
                break;
            case PageEvent.Unsubscribe e when key is { } thread:
                _model.Perform(new ConversationIntent.Unsubscribe(thread, e.Id));
                break;
            case PageEvent.CopyCode e:
                _model.Perform(new ConversationIntent.CopyCode(e.Code));
                break;
            case PageEvent.OpenSignInLink e when key is { } thread && _model.Message(e.MessageId)?.LoginLink is { } link:
                _model.Perform(new ConversationIntent.OpenSignInLink(thread, link));
                break;
            case PageEvent.Unsnooze:
                _model.Unsnooze();
                break;
            case PageEvent.OpenAttachment e when key is { } thread:
                _model.Perform(new ConversationIntent.OpenAttachment(thread, e.MessageId, e.AttachmentId));
                break;
            case PageEvent.PreviewAttachment e:
                PreviewAttachment(e.MessageId, e.AttachmentId);
                break;
            case PageEvent.SaveAll e:
                _model.DownloadAttachments(e.MessageId);
                break;
            case PageEvent.CloseSummary:
                _model.SetSummary(new SummaryState.None());
                break;
            case PageEvent.SetUpAi:
                OpenSettingsForAi();
                break;
            case PageEvent.Retry:
                _model.RetryLoad();
                break;
            case PageEvent.Link e:
                Link(e.Href);
                break;
            case PageEvent.Key e:
                ForwardedKey(e.Chord);
                break;
            case PageEvent.ReplyText e:
                _model.ReplyText = e.Text;
                break;
            case PageEvent.ReplyFocus e:
                _model.IsReplyFocused = e.Focused || _model.ReplyText.Length > 0;
                break;
            case PageEvent.ReplyAllChanged e:
                _model.ReplyAllSelected = e.All;
                break;
            case PageEvent.SendReply:
                _model.SendReply();
                break;
            case PageEvent.PopOut:
                _model.PopOutReply();
                break;
            case PageEvent.DraftWithAi when key is { } thread:
                _model.Perform(new ConversationIntent.DraftWithAI(thread));
                break;
            case PageEvent.Suggestion e:
                _model.ApplySuggestion(e.Text);
                break;
            case PageEvent.MoreIdeas when key is { } thread:
                _model.Perform(new ConversationIntent.MoreIdeas(thread));
                _model.RefreshSuggestions(more: true);
                break;
            case PageEvent.FromAccount e:
                var (account, address) = ReplyFromOption.ParseKey(e.Id);
                _model.SelectFrom(account, address);
                break;
            default:
                break;
        }
    }

    private void MessageAction(ThreadKey key, PageEvent.MessageAction action)
    {
        switch (action.Action)
        {
            case "markUnread":
                _model.Perform(new ConversationIntent.MarkUnreadFromHere(key, action.Id));
                break;
            case "showOriginal":
                _model.Perform(new ConversationIntent.ShowOriginal(key, action.Id));
                break;
            case "print":
                _model.Perform(new ConversationIntent.PrintMessage(key, action.Id));
                break;
            case "look":
                _model.ToggleLook(action.Id);
                break;
            case "download":
                _model.DownloadAttachments(action.Id);
                break;
            case "trash":
                _model.Perform(new ConversationIntent.TrashMessage(key, action.Id));
                break;
            default:
                break;
        }
    }

    /// <summary>The same policy as every link of the app: web links to the browser, mailto to the composer, everything else cancelled.</summary>
    private void Link(string href)
    {
        var decision = NavigationPolicy.Decide(href, NavigationKind.LinkActivated);
        switch (decision.Action)
        {
            case NavigationAction.OpenExternally when decision.Url is { } address:
                OpenExternal(address);
                break;
            case NavigationAction.Mailto when decision.Url is { } mailto:
                _model.Perform(new ConversationIntent.ComposeTo(mailto));
                break;
            default:
                break;
        }
    }
}
