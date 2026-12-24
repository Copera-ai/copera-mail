using System.Globalization;
using GNative.Desktop.Mail;

namespace GNative.Desktop.Shell;

/// <summary>
/// What the menus, the single keys, the tray and the context menus can ask for (<c>AppCommand</c> of the Mac app). A command is a name:
/// the shortcut-driven ones use the case names of the Mac's <c>ShortcutCommand</c> (<c>newMessage</c>, <c>goInbox</c>, <c>switchAccount.3</c>)
/// so the Preferences part can map its table by name; the rest have fixed keys.
/// </summary>
public readonly record struct AppCommand(string Id)
{
    // Commands whose keys come from the shortcut set.
    public static AppCommand NewMessage { get; } = new("newMessage");

    public static AppCommand Reply { get; } = new("reply");

    public static AppCommand ReplyAll { get; } = new("replyAll");

    public static AppCommand Forward { get; } = new("forward");

    public static AppCommand Archive { get; } = new("archive");

    public static AppCommand Trash { get; } = new("trash");

    public static AppCommand MarkUnread { get; } = new("markUnread");

    public static AppCommand Star { get; } = new("star");

    public static AppCommand MoveTo { get; } = new("moveTo");

    public static AppCommand EditLabels { get; } = new("editLabels");

    public static AppCommand NextConversation { get; } = new("nextConversation");

    public static AppCommand PreviousConversation { get; } = new("previousConversation");

    public static AppCommand MessageSearch { get; } = new("messageSearch");

    public static AppCommand GoToFolder { get; } = new("goToFolder");

    public static AppCommand GoInbox { get; } = new("goInbox");

    public static AppCommand GoStarred { get; } = new("goStarred");

    public static AppCommand GoDrafts { get; } = new("goDrafts");

    public static AppCommand GoSent { get; } = new("goSent");

    public static AppCommand GoAllMail { get; } = new("goAllMail");

    public static AppCommand GoSpam { get; } = new("goSpam");

    public static AppCommand GoTrash { get; } = new("goTrash");

    public static AppCommand ShowAllAccounts { get; } = new("showAllAccounts");

    public static AppCommand SwitchAccount(int number) => new("switchAccount." + number.ToString(CultureInfo.InvariantCulture));

    // Fixed commands.
    public static AppCommand AddAccount { get; } = new("addAccount");

    public static AppCommand Synchronize { get; } = new("synchronize");

    public static AppCommand Settings { get; } = new("settings");

    public static AppCommand Quit { get; } = new("quit");

    public static AppCommand MarkAllRead { get; } = new("markAllRead");

    public static AppCommand ReportSpam { get; } = new("reportSpam");

    public static AppCommand MarkImportant { get; } = new("markImportant");

    public static AppCommand NewLabel { get; } = new("newLabel");

    public static AppCommand NewView { get; } = new("newView");

    public static AppCommand NewMessageInWindow { get; } = new("newMessageInWindow");

    public static AppCommand OpenInNewWindow { get; } = new("openInNewWindow");

    public static AppCommand AttachFiles { get; } = new("attachFiles");

    public static AppCommand ExportPdf { get; } = new("exportPDF");

    public static AppCommand InsertTemplate { get; } = new("insertTemplate");

    public static AppCommand IncludeOriginalAttachments { get; } = new("includeOriginalAttachments");

    public static AppCommand ForwardAsAttachment { get; } = new("forwardAsAttachment");

    public static AppCommand OpenInGmail { get; } = new("openInGmail");

    public static AppCommand CopyLink { get; } = new("copyLink");

    public static AppCommand CopyGmailLink { get; } = new("copyGmailLink");

    public static AppCommand FilterLikeThese { get; } = new("filterLikeThese");

    public static AppCommand SendAgain { get; } = new("sendAgain");

    public static AppCommand SendAndArchive { get; } = new("sendAndArchive");

    public static AppCommand PrintConversation { get; } = new("printConversation");

    public static AppCommand AddLink { get; } = new("addLink");

    public static AppCommand ClearFormatting { get; } = new("clearFormatting");

    public static AppCommand RawSource { get; } = new("rawSource");

    public static AppCommand ExpandMessages { get; } = new("expandMessages");

    public static AppCommand LightBackground { get; } = new("lightBackground");

    public static AppCommand ShowFormatBar { get; } = new("showFormatBar");

    public static AppCommand CcField { get; } = new("ccField");

    public static AppCommand BccField { get; } = new("bccField");

    public static AppCommand ToggleSidebar { get; } = new("toggleSidebar");

    public static AppCommand ToggleViewingPane { get; } = new("toggleViewingPane");

    public static AppCommand Filter(ListFilter filter) => new("filter." + filter);

    public static AppCommand Format(FormatAction action) => new("format." + action);

    public static AppCommand Help(HelpLink link) => new("help." + link);

    public override string ToString() => Id;
}

/// <summary>The composer's formatting commands (the Format menu).</summary>
public enum FormatAction
{
    Bold,
    Italic,
    Underline,
    Bigger,
    Smaller,
    BulletedList,
    DashedList,
    NumberedList,
    CodeInline,
    CodeBlock,
    Indent,
    Outdent,
    QuoteIncrease,
    QuoteDecrease,
}

/// <summary>The links of the Help menu.</summary>
public enum HelpLink
{
    Faqs,
    Feedback,
    Support,
    Acknowledgements,
}

/// <summary>Where the Help menu goes (the project's public pages).</summary>
public static class HelpLinks
{
    public static Uri Address(HelpLink link) => link switch
    {
        HelpLink.Faqs => new Uri("https://github.com/christiancuri/gnative#readme"),
        HelpLink.Feedback => new Uri("https://github.com/christiancuri/gnative/issues/new"),
        HelpLink.Support => new Uri("https://github.com/christiancuri/gnative/issues"),
        HelpLink.Acknowledgements => new Uri("https://github.com/christiancuri/gnative/blob/main/LICENSE"),
        _ => throw new ArgumentOutOfRangeException(nameof(link)),
    };
}
