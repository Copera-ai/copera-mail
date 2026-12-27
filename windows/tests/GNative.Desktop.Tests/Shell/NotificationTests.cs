using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Shell;

namespace GNative.Desktop.Tests.Shell;

public class NotificationTests
{
    private static readonly AccountId A = new("a");
    private static readonly AccountId B = new("b");

    [Fact]
    public void TheArgumentsRoundTripWhateverTheIds()
    {
        var payload = new NotificationPayload(new AccountId("acct 1&x=y"), "Label_9", "18f3c0&=?%");
        var text = NotificationArguments.Encode(payload, NotificationActions.Archive);
        Assert.DoesNotContain(" ", text, StringComparison.Ordinal);
        var parsed = NotificationArguments.Parse(text);
        Assert.Equal(NotificationActions.Archive, parsed!.Value.Action);
        Assert.Equal(payload, parsed.Value.Payload);
    }

    [Fact]
    public void ATextThatIsNotCompleteIsRefused()
    {
        Assert.Null(NotificationArguments.Parse(null));
        Assert.Null(NotificationArguments.Parse(string.Empty));
        Assert.Null(NotificationArguments.Parse("account=a&mailbox=INBOX&thread=t"));
        Assert.Null(NotificationArguments.Parse("gn=1&mailbox=INBOX&thread=t"));
        Assert.Null(NotificationArguments.Parse("gn=1&account=&mailbox=INBOX&thread=t"));
        Assert.Null(NotificationArguments.Parse("gn=1&account=a&mailbox=INBOX&thread="));
        Assert.Null(NotificationArguments.Parse("gn=1&account=a&thread=t"));
        Assert.Null(NotificationArguments.Parse("gn=1&account=a&mailbox=INBOX&thread=" + new string('x', 5_000)));
    }

    [Fact]
    public void ThePlainClickIsTheDefaultAction()
    {
        var parsed = NotificationArguments.Parse("gn=1&account=a&mailbox=INBOX&thread=t1");
        Assert.Equal(NotificationActions.Default, parsed!.Value.Action);
    }

    [Fact]
    public void TheRouterNeverProducesAUnifiedViewAndDropsUnknownAccounts()
    {
        var known = new HashSet<AccountId> { A, B };
        Assert.Equal(B, NotificationRouter.Intent(new NotificationPayload(B, "INBOX", "t1"), known)!.Account);
        Assert.Null(NotificationRouter.Intent(new NotificationPayload(new AccountId("gone"), "INBOX", "t1"), known));
        Assert.Null(NotificationRouter.Intent(null, known));
        var label = NotificationRouter.Intent(new NotificationPayload(A, "Label_9", "t"), known);
        Assert.Equal(MailboxSelection.Label(A, "Label_9"), label!.Mailbox);
    }

    [Fact]
    public void LabelIdsMapToTheSidebarAndBack()
    {
        Assert.Equal(MailboxSelection.System(SystemMailbox.Inbox), MailboxLabels.Selection("INBOX", A));
        Assert.Equal(MailboxSelection.System(SystemMailbox.Sent), MailboxLabels.Selection("SENT", A));
        Assert.Equal(MailboxSelection.System(SystemMailbox.Drafts), MailboxLabels.Selection("DRAFT", A));
        Assert.Equal(MailboxSelection.Label(A, "Label_1"), MailboxLabels.Selection("Label_1", A));
        Assert.Null(MailboxLabels.LabelId(SystemMailbox.AllMail));
        Assert.Null(MailboxLabels.LabelId(SystemMailbox.Snoozed));
        Assert.Equal("STARRED", MailboxLabels.LabelId(SystemMailbox.Starred));
    }

    [Fact]
    public void ThePayloadNamesTheAccountAndItsInboxThread()
    {
        var intent = new NotificationPayload(B, "INBOX", "b-new").Intent;
        Assert.Equal(new NavigationIntent(B, MailboxSelection.System(SystemMailbox.Inbox), "b-new"), intent);
        Assert.Equal(new ThreadKey(B, "b-new"), intent.Key);
    }

    [Fact]
    public void TheToastHasTheButtonsAndEscapesEverything()
    {
        var note = new MailNotification("n1", "Tom\u00e1s <Rey> & co", "\"Q1\" roadmap: <script>", new NotificationPayload(B, "INBOX", "t'1"), HasCode: false);
        var xml = ToastXml.Build(note);
        var document = System.Xml.Linq.XDocument.Parse(xml); // well-formed whatever the text
        var texts = document.Descendants("text").Select(element => element.Value).ToList();
        Assert.Equal(["Tom\u00e1s <Rey> & co", "\"Q1\" roadmap: <script>"], texts);
        var actions = document.Descendants("action").ToList();
        Assert.Equal(["Archive", "Trash"], actions.Select(action => (string?)action.Attribute("content")));
        Assert.Equal("Critical", (string?)actions[1].Attribute("hint-buttonStyle"));
        Assert.All(actions, action => Assert.Equal("background", (string?)action.Attribute("activationType")));
        var launch = NotificationArguments.Parse((string?)document.Root!.Attribute("launch"));
        Assert.Equal(NotificationActions.Default, launch!.Value.Action);
        Assert.Equal(note.Payload, launch.Value.Payload);
        Assert.Equal(NotificationActions.Trash, NotificationArguments.Parse((string?)actions[1].Attribute("arguments"))!.Value.Action);
    }

    [Fact]
    public void ACodeAddsCopyCodeFirst()
    {
        var note = new MailNotification("n2", "Forge", "Your code is 482913", new NotificationPayload(A, "INBOX", "t"), HasCode: true);
        var actions = System.Xml.Linq.XDocument.Parse(ToastXml.Build(note)).Descendants("action").ToList();
        Assert.Equal(["Copy Code", "Archive", "Trash"], actions.Select(action => (string?)action.Attribute("content")));
        Assert.Equal(NotificationActions.CopyCode, NotificationArguments.Parse((string?)actions[0].Attribute("arguments"))!.Value.Action);
    }

    [Fact]
    public void TheBannerChoiceIsTheFirstButtonAndTheOthersFollow()
    {
        var payload = new NotificationPayload(A, "INBOX", "t");
        string[] Buttons(BannerAction primary, bool code = false) => [.. System.Xml.Linq.XDocument.Parse(ToastXml.Build(new MailNotification("n", "T", "B", payload, code, primary))).Descendants("action").Select(action => (string)action.Attribute("content")!)];
        Assert.Equal(["Mark as Read", "Archive", "Trash"], Buttons(BannerAction.MarkRead));
        Assert.Equal(["Trash", "Archive"], Buttons(BannerAction.Trash));
        Assert.Equal(["Copy Code", "Mark as Read", "Archive", "Trash"], Buttons(BannerAction.MarkRead, code: true));
        var read = System.Xml.Linq.XDocument.Parse(ToastXml.Build(new MailNotification("n", "T", "B", payload, Primary: BannerAction.MarkRead))).Descendants("action").First();
        Assert.Equal(NotificationActions.MarkRead, NotificationArguments.Parse((string?)read.Attribute("arguments"))!.Value.Action);
        Assert.Null(read.Attribute("hint-buttonStyle"));
    }

    private sealed class Responder(NavigationIntent? answer) : INotificationResponder
    {
        public List<(string Action, NotificationPayload Payload)> Calls { get; } = [];

        public Task<NavigationIntent?> HandleAsync(string action, NotificationPayload payload)
        {
            Calls.Add((action, payload));
            return Task.FromResult(answer);
        }
    }

    [Fact]
    public async Task APlainClickOpensTheIntentAndAButtonOnlyActs()
    {
        var intent = new NavigationIntent(B, MailboxSelection.Inbox, "t1");
        var opened = new List<NavigationIntent>();
        var acting = new Responder(null);
        var coordinator = new NotificationCoordinator(acting, i =>
        {
            opened.Add(i);
            return Task.CompletedTask;
        });
        Assert.True(await coordinator.HandleAsync(NotificationArguments.Encode(intent.PayloadFor(), NotificationActions.Archive)));
        Assert.Empty(opened);
        Assert.Equal(NotificationActions.Archive, acting.Calls.Single().Action);

        var navigating = new NotificationCoordinator(new Responder(intent), i =>
        {
            opened.Add(i);
            return Task.CompletedTask;
        });
        Assert.True(await navigating.HandleAsync("gn=1&account=b&mailbox=INBOX&thread=t1"));
        Assert.Equal([intent], opened);
    }

    [Fact]
    public async Task AnActivationThatIsNotOursIsIgnored()
    {
        var responder = new Responder(null);
        var coordinator = new NotificationCoordinator(responder, _ => Task.CompletedTask);
        Assert.False(await coordinator.HandleAsync("something=else"));
        Assert.False(await coordinator.HandleAsync(null));
        Assert.Empty(responder.Calls);
    }

    [Fact]
    public async Task NoNotificationsDoesNothing()
    {
        var none = new NoNotifications();
        Assert.False(await none.PrepareAsync());
        await none.PostAsync(new MailNotification("x", "t", "b", new NotificationPayload(A, "INBOX", "t")));
        await none.RemoveAsync(["x"]);
    }
}

internal static class IntentExtensions
{
    /// <summary>The payload a notification for this intent carries (system mailboxes by their Gmail label id).</summary>
    public static NotificationPayload PayloadFor(this NavigationIntent intent) => intent.Mailbox switch
    {
        MailboxSelection.SystemBox box => new NotificationPayload(intent.Account, MailboxLabels.LabelId(box.Mailbox) ?? "INBOX", intent.Thread),
        MailboxSelection.LabelBox label => new NotificationPayload(label.Account, label.LabelId, intent.Thread),
        _ => throw new ArgumentOutOfRangeException(nameof(intent)),
    };
}
