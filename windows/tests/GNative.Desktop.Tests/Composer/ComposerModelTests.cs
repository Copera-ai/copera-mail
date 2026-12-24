using GNative.Core.Model;
using GNative.Desktop.Composer;
using static GNative.Desktop.Tests.Composer.ComposerFixtures;

namespace GNative.Desktop.Tests.Composer;

/// <summary>Ported from ComposerModelTests.swift.</summary>
public class ComposerModelTests
{
    [Fact]
    public void ASnapshotKeepsEverythingEvenWithoutARecipient()
    {
        var model = Make(ComposerMode.Reply, Source());
        model.To = [];
        model.Subject = "Re: Q1 roadmap";
        Assert.Null(model.MakeOutgoing("<div>Hi</div>", "Hi"));
        var draft = model.Snapshot("<div>Hi</div>", "Hi");
        Assert.Equal(model.Id, draft.DraftId);
        Assert.Equal("Re: Q1 roadmap", draft.Subject);
        Assert.Equal("<div>Hi</div>", draft.Html);
        model.Restore(draft);
        Assert.Equal("Re: Q1 roadmap", model.Subject);
        Assert.Equal("<div>Hi</div>", model.BodyHtml);
    }

    [Fact]
    public void ReplyGoesToTheSenderAndKeepsTheReceivingAddress()
    {
        var model = Make(ComposerMode.Reply, Source());
        Assert.Equal(["tomas@nodo.example"], model.To.Select(a => a.Email));
        Assert.Empty(model.Cc);
        Assert.Equal("Re: Q1 roadmap", model.Subject);
        Assert.Equal("lia@atelier.example", model.From.Email);
        Assert.Equal(Atelier, model.AccountId);
    }

    [Fact]
    public void ReplyAllDropsMeAndDuplicates()
    {
        var source = Source(to: ["lia@atelier.example", "Ana@nodo.example"], cc: ["ana@nodo.example", "tomas@nodo.example", "studio@atelier.example"]);
        var model = Make(ComposerMode.ReplyAll, source);
        Assert.Equal(["tomas@nodo.example"], model.To.Select(a => a.Email));
        Assert.Equal(["Ana@nodo.example"], model.Cc.Select(a => a.Email));
        Assert.True(model.ShowsCc);
    }

    [Fact]
    public void ReplyToMyOwnMessageGoesToItsRecipients()
    {
        var model = Make(ComposerMode.Reply, Source(from: "lia@atelier.example", to: ["tomas@nodo.example"]));
        Assert.Equal(["tomas@nodo.example"], model.To.Select(a => a.Email));
    }

    [Fact]
    public void ReplyToPrefersTheReplyToHeader()
    {
        var source = Source() with { ReplyTo = new EmailAddress("team@nodo.example") };
        Assert.Equal(["team@nodo.example"], Make(ComposerMode.Reply, source).To.Select(a => a.Email));
    }

    [Fact]
    public void ForwardHasNoRecipientsAndQuotesTheMessage()
    {
        var model = Make(ComposerMode.Forward, Source());
        Assert.Empty(model.To);
        Assert.Equal("Fwd: Q1 roadmap", model.Subject);
        Assert.Contains("Forwarded message", model.BodyHtml, StringComparison.Ordinal);
        Assert.Contains("Can you send the deck?", model.BodyHtml, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSubjectPrefixIsNotDoubled()
    {
        Assert.Equal("RE: hi", ComposerReply.Subject(ComposerMode.Reply, "RE: hi"));
        Assert.Equal("Fw: hi", ComposerReply.Subject(ComposerMode.Forward, "Fw: hi"));
        Assert.Equal("hi", ComposerReply.Subject(ComposerMode.New, " hi "));
    }

    [Fact]
    public void TheQuoteEscapesTheAttribution()
    {
        var source = Source() with { Sender = new EmailAddress("x@nodo.example", "<b>x</b>") };
        var html = ComposerReply.QuoteHtml(ComposerMode.Reply, source, Zone);
        Assert.DoesNotContain("<b>x</b>", html, StringComparison.Ordinal);
        Assert.Contains("gmail_quote", html, StringComparison.Ordinal);
    }

    [Fact]
    public void SwitchingAccountChangesTheSignature()
    {
        var model = Make();
        Assert.Equal(Personal, model.From.AccountId);
        Assert.Equal("p1", model.SelectedSignatureId);
        var revision = model.SignatureRevision;
        model.From = Senders[1];
        Assert.Equal(Atelier, model.AccountId);
        Assert.Equal("a1", model.SelectedSignatureId);
        Assert.Equal(revision + 1, model.SignatureRevision);
        model.From = Senders[0];
        Assert.Equal("p1", model.SelectedSignatureId);
    }

    [Fact]
    public void AChosenSignatureSurvivesAnAccountSwitch()
    {
        var model = Make();
        model.From = Senders[1];
        model.ChooseSignature("a2");
        model.From = Senders[2];
        Assert.Equal("a2", model.SelectedSignatureId);
        model.ChooseSignature(null);
        Assert.Null(model.SelectedSignature);
    }

    [Fact]
    public void SendNeedsARecipient()
    {
        var model = Make();
        Assert.IsType<SendBlocker.NoRecipients>(model.Blocker);
        Assert.False(model.CanSend);
        Assert.Null(model.MakeOutgoing("<div>x</div>", "x"));
        model.AddRecipient(new EmailAddress("tomas@nodo.example"), RecipientField.To);
        Assert.True(model.CanSend);
    }

    [Fact]
    public void AnInvalidAddressBlocksSend()
    {
        var model = Make(to: [new EmailAddress("tomas@nodo")]);
        Assert.Equal(new SendBlocker.InvalidAddress("tomas@nodo"), model.Blocker);
        model.RemoveRecipient(new EmailAddress("tomas@nodo"), RecipientField.To);
        model.AddRecipient(new EmailAddress("tomas@nodo.example"), RecipientField.Bcc);
        Assert.Null(model.Blocker);
    }

    [Fact]
    public void WarningsForAnEmptySubjectAndBody()
    {
        var model = Make(to: [new EmailAddress("tomas@nodo.example")]);
        Assert.Equal([SendWarning.EmptySubject, SendWarning.EmptyBody], model.Warnings);
        model.Subject = "Hi";
        model.BodyIsEmpty = false;
        Assert.Empty(model.Warnings);
    }

    [Fact]
    public void OutgoingCarriesEverything()
    {
        var model = Make(ComposerMode.Reply, Source());
        model.AddAttachment(new ComposerAttachment("deck.pdf", 1_400_000, "application/pdf") { Id = "f1" });
        var draft = model.MakeOutgoing("<div>ok</div>", "ok");
        Assert.NotNull(draft);
        Assert.Equal(["tomas@nodo.example"], draft.To.Select(a => a.Email));
        Assert.Equal(["deck.pdf"], draft.Attachments.Select(a => a.Filename));
        Assert.Equal("t1", draft.InReplyTo?.ThreadId);
        Assert.Equal(ComposerMode.Reply, draft.Mode);
        Assert.Null(draft.ScheduledAt);
        Assert.Equal("1 file, 1.4 MB", model.AttachmentSummary);
    }

    [Fact]
    public void Scheduling()
    {
        var model = Make(to: [new EmailAddress("tomas@nodo.example")]);
        Assert.Throws<ScheduleTooSoonException>(() => model.SetSchedule(Now.AddSeconds(30)));
        var later = Now.AddHours(20);
        model.SetSchedule(later);
        Assert.Equal(later, model.MakeOutgoing(string.Empty, string.Empty)?.ScheduledAt);
        Assert.StartsWith("Schedule", model.SendTitle, StringComparison.Ordinal);
        model.SetSchedule(null);
        Assert.Equal("Send from Personal", model.SendTitle);
    }

    [Fact]
    public void PresetsAreInTheFutureAndOrdered()
    {
        var presets = SendLaterPreset.Presets(Now, Zone);
        Assert.True(presets.Count >= 2);
        Assert.All(presets, preset => Assert.True(preset.Date > Now));
        Assert.Equal(presets.OrderBy(preset => preset.Date).ToList(), presets.ToList());
    }

    [Fact]
    public void TheDraftStateFollowsEdits()
    {
        var model = Make();
        Assert.Equal(string.Empty, model.DraftStatusText());
        model.DraftSaved(Now);
        Assert.Equal("Draft saved just now", model.DraftStatusText());
        Assert.Equal("Draft saved", model.DraftStatusText(shortText: true));
        model.Subject = "x";
        Assert.Equal(DraftState.Unsaved, model.DraftState);
    }

    [Fact]
    public void TheDraftRowIsADraftOfTheSenderAccount()
    {
        var model = Make(to: [new EmailAddress("tomas@nodo.example", "Tomás Reis")]);
        model.Subject = "Hello";
        var row = model.DraftRow();
        Assert.True(ThreadRowDraft.IsDraft);
        Assert.Equal(Personal, row.Key.Account);
        Assert.Equal("To Tomás Reis", row.SenderName);
    }

    [Fact]
    public void TemplatesFillVariablesAndTheSubject()
    {
        var model = Make(to: [new EmailAddress("tomas@nodo.example", "Tomás Reis")]);
        var template = new ComposerTemplate(
            "t",
            "Intro",
            "Hello {{ recipient.first_name }}",
            "<div>Hi {{ recipient.first_name }}, {{ custom.Topic | the roadmap }} - {{ nope }} {{ from.full_name }}</div>");
        var result = model.ApplyTemplate(template);
        Assert.Equal("Hello Tomás", model.Subject);
        Assert.Equal("<div>Hi Tomás, the roadmap - {{ nope }} Lia Duarte</div>", result.Html);
        Assert.Equal(template, model.Template);
    }

    [Fact]
    public void TemplateVariablesAreEscapedInHtml()
    {
        var context = new ComposerTemplates.Context(Now, Zone) { Recipient = new EmailAddress("a@x.example", "A <b>") };
        Assert.Equal("A &lt;b&gt;", ComposerTemplates.Expand("{{ recipient.full_name }}", context, html: true));
        Assert.Equal("12/17/25", ComposerTemplates.Expand("{{ now.date_short }}", context));
    }

    [Fact]
    public void AddressParsing()
    {
        Assert.Equal(new EmailAddress("tomas@nodo.example", "Tomás Reis"), ComposerAddresses.Parse("Tomás Reis <tomas@nodo.example>"));
        Assert.Equal("Reis, Tomás", ComposerAddresses.Parse("\"Reis, Tomás\" <tomas@nodo.example>")?.Name);
        Assert.Null(ComposerAddresses.Parse("not an address"));
        Assert.Equal(
            ["a@x.example", "b@y.example", "c@z.example"],
            ComposerAddresses.ParseList("a@x.example, B <b@y.example>; c@z.example").Select(a => a.Email));
        Assert.True(ComposerAddresses.IsValidAddress("a@x.example"));
        Assert.False(ComposerAddresses.IsValidAddress("a@x"));
        Assert.Equal("TR", new EmailAddress("t@x.example", "Tomás Reis").Initials());
    }

    [Fact]
    public void AnOtherAddressBecomesAnAliasOfTheCurrentAccount()
    {
        var model = Make();
        Assert.False(model.UseOtherAddress("not valid"));
        Assert.True(model.UseOtherAddress("billing@personal.example"));
        Assert.True(model.From.IsAlias);
        Assert.Equal(Personal, model.AccountId);
        Assert.Contains(model.Senders, sender => sender.Email == "billing@personal.example");
    }
}
