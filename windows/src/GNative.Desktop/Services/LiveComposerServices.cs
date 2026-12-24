using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using GNative.Core.AI;
using GNative.Core.Auth;
using GNative.Core.Mail;
using GNative.Core.Mime;
using GNative.Core.Model;
using GNative.Core.Preferences;
using GNative.Core.Web;
using GNative.Desktop.Composer;

namespace GNative.Desktop.Services;

/// <summary>What the composer needs from the engine, behind the account boundary (the Mac's AppServices+Sending and ComposerBackend).</summary>
public sealed class LiveComposerBackend : IComposerBackend
{
    private readonly AppServices _services;

    public LiveComposerBackend(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    public async Task<SendTicket> SendAsync(OutgoingDraft draft, TimeSpan undoDelay, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var account = draft.From.AccountId;
        var message = await BuildAsync(draft, cancellationToken).ConfigureAwait(false);
        var send = await _services.QueueSendAsync(
            message,
            account,
            undoDelay,
            draft.ScheduledAt,
            DraftIdOf(draft.DraftId),
            draft.InReplyTo?.ThreadId,
            cancellationToken).ConfigureAwait(false);
        return new SendTicket(send.Id, account, draft.ScheduledAt);
    }

    public Task<bool> CancelAsync(SendTicket ticket, CancellationToken cancellationToken = default) =>
        _services.CancelSendAsync(ticket.AccountId, ticket.Id, cancellationToken);

    public Task SaveAsync(OutgoingDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var stored = new Draft(
            draft.From.AccountId,
            id: DraftIdOf(draft.DraftId),
            threadId: draft.InReplyTo?.ThreadId,
            subject: draft.Subject,
            to: [.. draft.To],
            cc: [.. draft.Cc],
            bcc: [.. draft.Bcc],
            bodyHtml: draft.Html);
        return _services.SaveDraftAsync(stored, cancellationToken);
    }

    public Task DiscardAsync(Guid draftId, AccountId account, CancellationToken cancellationToken = default) =>
        _services.DiscardDraftAsync(account, DraftIdOf(draftId), cancellationToken);

    /// <summary>The store keeps draft ids as upper-case GUID text.</summary>
    public static string DraftIdOf(Guid id) => id.ToString("D").ToUpperInvariant();

    private async Task<OutgoingMessage> BuildAsync(OutgoingDraft draft, CancellationToken cancellationToken)
    {
        static Mailbox Box(EmailAddress address) => address.Name is { Length: > 0 } name ? new Mailbox(name, address.Email) : new Mailbox(address.Email);

        var attachments = new List<OutgoingAttachment>();
        foreach (var file in draft.Attachments.Where(attachment => attachment.FilePath is not null))
        {
            var bytes = await File.ReadAllBytesAsync(file.FilePath!, cancellationToken).ConfigureAwait(false);
            attachments.Add(new OutgoingAttachment(file.Filename, file.MimeType, bytes));
        }

        string? inReplyTo = null;
        IReadOnlyList<string> references = [];
        if (draft.InReplyTo is { } thread && draft.InReplyToMessageId is { } messageId
            && await _services.Store.GetMessageAsync(thread.Account, messageId, cancellationToken).ConfigureAwait(false) is { RfcMessageId: { Length: > 0 } rfc } original)
        {
            inReplyTo = rfc.Trim('<', '>');
            references = [.. original.References.Select(reference => reference.Trim('<', '>')), inReplyTo];
        }

        return new OutgoingMessage(Box(draft.From.Address))
        {
            To = [.. draft.To.Select(Box)],
            Cc = [.. draft.Cc.Select(Box)],
            Bcc = [.. draft.Bcc.Select(Box)],
            Subject = draft.Subject,
            Html = draft.Html,
            Text = draft.PlainText.Length == 0 ? null : draft.PlainText,
            InReplyTo = inReplyTo,
            References = references,
            Attachments = attachments,
        };
    }
}

/// <summary>The recipient fields' suggestions: the contacts the sync keeps, across all accounts, best first.</summary>
public sealed class LiveContacts : IComposerContacts
{
    private readonly AppServices _services;

    public LiveContacts(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    public async Task<IReadOnlyList<ContactSuggestion>> SuggestionsAsync(string query, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var best = new Dictionary<string, ContactSuggestion>(StringComparer.OrdinalIgnoreCase);
        foreach (var account in _services.OrderedAccounts())
        {
            foreach (var suggestion in await _services.Store.GetSuggestionsAsync(account.Id, query, limit, cancellationToken).ConfigureAwait(false))
            {
                if (!best.TryGetValue(suggestion.Email, out var known) || suggestion.Score > known.Score)
                {
                    best[suggestion.Email] = suggestion;
                }
            }
        }

        return [.. best.Values.OrderByDescending(suggestion => suggestion.Score).ThenBy(suggestion => suggestion.Name ?? suggestion.Email, StringComparer.OrdinalIgnoreCase).Take(limit)];
    }

    /// <summary>The ways to send, for the From picker: every account's own address, then its Gmail aliases.</summary>
    public static async Task<IReadOnlyList<ComposerSender>> SendersAsync(AppServices services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var result = new List<ComposerSender>();
        foreach (var account in services.OrderedAccounts())
        {
            foreach (var address in await services.SenderAddressesAsync(account.Id, cancellationToken).ConfigureAwait(false))
            {
                result.Add(new ComposerSender(account.Id, account.Name, address.Name ?? account.Name, address.Email, address.IsAlias));
            }
        }

        return result;
    }
}

/// <summary>"Draft with AI", the AI Home, the account choice, quick replies and summaries, over GNative.Core.AI (LiveAIComposeService.swift).</summary>
public sealed partial class LiveAiCompose : IAiComposeService
{
    private readonly PreferencesStore _preferences;
    private readonly IApiKeyStore _keys;
    private readonly AgentSearch _search;
    private readonly HttpClient _http;

    public LiveAiCompose(PreferencesStore preferences, IApiKeyStore keys, AgentSearch search, HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(http);
        _preferences = preferences;
        _keys = keys;
        _search = search;
        _http = http;
    }

    public async Task<AiAvailability> AvailabilityAsync(CancellationToken cancellationToken = default) =>
        (await AssistantAsync(cancellationToken).ConfigureAwait(false)).Assistant.IsConfigured ? AiAvailability.Ready : AiAvailability.NotConfigured;

    public async IAsyncEnumerable<string> DraftAsync(AiDraftRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (assistant, writing) = await AssistantAsync(cancellationToken).ConfigureAwait(false);
        // A reply is written from the thread (body only); an empty prompt then means "a suitable reply".
        var stream = request.ReplyContext is { Length: > 0 } context
            ? assistant.QuickReply(context, request.Prompt.Length == 0 ? null : request.Prompt, writing, cancellationToken)
            : assistant.Draft(request.Prompt, null, writing, cancellationToken);
        await foreach (var piece in Pieces(stream, request.Prompt, cancellationToken).ConfigureAwait(false))
        {
            yield return piece;
        }
    }

    public async IAsyncEnumerable<string> RefineAsync(AiRefineRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (assistant, writing) = await AssistantAsync(cancellationToken).ConfigureAwait(false);
        var stream = assistant.Refine(request.Text, request.Instruction, request.ReplyContext, writing, cancellationToken);
        await foreach (var chunk in Guarded(stream, cancellationToken).ConfigureAwait(false))
        {
            if (chunk is AIChunk.TextChunk text)
            {
                yield return text.Value;
            }
        }
    }

    public async Task<AiSenderPick?> PickSenderAsync(string prompt, IReadOnlyList<ComposerSender> among, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(among);
        if (among.Count == 0)
        {
            return null;
        }

        var (assistant, _) = await AssistantAsync(cancellationToken).ConfigureAwait(false);
        var chosen = await assistant.ChooseSenderAsync([.. among.Select(sender => sender.Email)], [], null, prompt, cancellationToken).ConfigureAwait(false);
        return among.FirstOrDefault(sender => string.Equals(sender.Email, chosen, StringComparison.OrdinalIgnoreCase)) is { } sender
            ? new AiSenderPick(sender, RecipientName(prompt))
            : null;
    }

    /// <summary>Three quick replies, or three more when <paramref name="previous"/> holds the ones already shown. Empty without a provider.</summary>
    public async Task<IReadOnlyList<string>> SuggestionsAsync(string thread, IReadOnlyList<string> previous, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ArgumentNullException.ThrowIfNull(previous);
        var (assistant, writing) = await AssistantAsync(cancellationToken).ConfigureAwait(false);
        if (!assistant.IsConfigured)
        {
            return [];
        }

        try
        {
            return previous.Count == 0
                ? await assistant.SuggestRepliesAsync(thread, writing, cancellationToken).ConfigureAwait(false)
                : await assistant.MoreIdeasAsync(thread, previous, writing, cancellationToken).ConfigureAwait(false);
        }
        catch (AIException)
        {
            return [];
        }
    }

    /// <summary>The summary of a conversation (with highlight markers; <c>AITasks.SplitHighlights</c> reads them). <paramref name="onText"/> sees the text so far.</summary>
    public async Task<AiSummaryOutcome> SummaryAsync(string text, Action<string> onText, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(onText);
        var (assistant, _) = await AssistantAsync(cancellationToken).ConfigureAwait(false);
        if (!assistant.IsConfigured)
        {
            return new AiSummaryOutcome(null, true);
        }

        try
        {
            var result = new System.Text.StringBuilder();
            await foreach (var chunk in assistant.Summarize(text, cancellationToken).ConfigureAwait(false))
            {
                if (chunk is AIChunk.TextChunk piece)
                {
                    _ = result.Append(piece.Value);
                    onText(result.ToString());
                }
            }

            return result.Length == 0 ? new AiSummaryOutcome(null, false) : new AiSummaryOutcome(result.ToString(), false);
        }
        catch (AIException)
        {
            return new AiSummaryOutcome(null, false);
        }
    }

    /// <summary>"Write to Tomás about ..." gives "Tomás": the first capitalised word after "to", "for" or "para".</summary>
    public static string? RecipientName(string prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var match = NameAfterPreposition().Match(prompt);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>The provider the preferences choose, read at each use so a change in Settings counts at once.</summary>
    private async Task<(AIAssistant Assistant, string? Writing)> AssistantAsync(CancellationToken cancellationToken)
    {
        var preferences = _preferences.App.Ai;
        var writing = preferences.WritingInstructions.Length == 0 ? null : preferences.WritingInstructions;
        if (!preferences.Enabled)
        {
            return (new AIAssistant(null), writing);
        }

        var effort = preferences.Effort == AIEffortChoice.Default ? null : EffortNames.Parse(preferences.Effort.ToString().ToLowerInvariant());
        var agent = new AIAgentOptions(preferences.Provider == AIProvider.Codex && preferences.Speed == AISpeed.Fast, effort);
        try
        {
            var provider = await AIProviderFactory.MakeAsync(LiveAiSettings.ChoiceOf(preferences), _keys, _search, _http, agent, cancellationToken).ConfigureAwait(false);
            return (new AIAssistant(provider), writing);
        }
        catch (AIException)
        {
            return (new AIAssistant(null), writing);
        }
    }

    private static async IAsyncEnumerable<string> Pieces(IAsyncEnumerable<AIChunk> stream, string request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var text = new System.Text.StringBuilder();
        var emitted = 0;
        await foreach (var chunk in Guarded(stream, cancellationToken).ConfigureAwait(false))
        {
            if (chunk is not AIChunk.TextChunk piece)
            {
                continue;
            }

            _ = text.Append(piece.Value);
            // The model may open with "SUBJECT: ..."; only the body goes into the message.
            var body = AITasks.ParseDraft(text.ToString(), request).Body;
            if (body.Length > emitted)
            {
                yield return body[emitted..];
                emitted = body.Length;
            }
        }
    }

    /// <summary>What the composer needs to know about a failure: set up AI again, or just try again.</summary>
    private static async IAsyncEnumerable<AIChunk> Guarded(IAsyncEnumerable<AIChunk> stream, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var enumerator = stream.GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            AIChunk current;
            try
            {
                if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                {
                    yield break;
                }

                current = enumerator.Current;
            }
            catch (AIException error)
            {
                throw new AiComposeException(error.Error.Kind is AIErrorKind.NotConfigured or AIErrorKind.Unauthorized or AIErrorKind.CliNotFound or AIErrorKind.NotSignedIn);
            }

            yield return current;
        }
    }

    [GeneratedRegex(@"(?i:\b(?:to|for|para)\s+)(\p{Lu}[\p{L}'\u2019-]+)", RegexOptions.CultureInvariant)]
    private static partial Regex NameAfterPreposition();
}

/// <summary>How a summary ended: the text, or "set up AI" (<see cref="NotConfigured"/>), or a plain failure (both empty).</summary>
public sealed record AiSummaryOutcome(string? Text, bool NotConfigured);
