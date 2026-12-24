using System.Globalization;

namespace GNative.Core.Gmail;

public sealed partial class GmailClient
{
    private sealed record RawMessageBody
    {
        public string[]? LabelIds { get; init; }

        public required string Raw { get; init; }

        public string? ThreadId { get; init; }
    }

    private sealed record DraftBody
    {
        public required RawMessageBody Message { get; init; }
    }

    private sealed record DraftSendBody
    {
        public required string Id { get; init; }
    }

    private sealed record BatchModifyBody
    {
        public required IReadOnlyList<string> AddLabelIds { get; init; }

        public required IReadOnlyList<string> Ids { get; init; }

        public required IReadOnlyList<string> RemoveLabelIds { get; init; }
    }

    // MARK: Profile

    public Task<GmailProfile> GetProfileAsync(CancellationToken cancellationToken = default) =>
        FetchAsync<GmailProfile>(Call.ForGmail("users.getProfile", "GET", "/profile", GmailCost.GetProfile), cancellationToken);

    // MARK: Threads

    public Task<ThreadList> ListThreadsAsync(ListParams? parameters = null, CancellationToken cancellationToken = default) =>
        FetchAsync<ThreadList>(
            Call.ForGmail("users.threads.list", "GET", "/threads", GmailCost.ThreadsList, query: (parameters ?? new ListParams()).QueryItems()),
            cancellationToken);

    /// <param name="headers">With <see cref="MessageFormat.Metadata"/>, only these headers come back (all of them when empty).</param>
    public Task<GmailThread> GetThreadAsync(
        string id,
        MessageFormat format = MessageFormat.Full,
        IReadOnlyList<string>? headers = null,
        CancellationToken cancellationToken = default) =>
        FetchAsync<GmailThread>(GetThreadCall(id, format, headers ?? []), cancellationToken);

    public Task<GmailThread> ModifyThreadAsync(string id, ModifyLabels change, CancellationToken cancellationToken = default) =>
        FetchAsync<GmailThread>(
            Call.ForGmail(
                "users.threads.modify",
                "POST",
                $"/threads/{Segment(id)}/modify",
                GmailCost.ThreadsModify,
                body: GmailJson.Serialize(change)),
            cancellationToken);

    // MARK: Messages

    public Task<MessageList> ListMessagesAsync(ListParams? parameters = null, CancellationToken cancellationToken = default) =>
        FetchAsync<MessageList>(
            Call.ForGmail("users.messages.list", "GET", "/messages", GmailCost.MessagesList, query: (parameters ?? new ListParams()).QueryItems()),
            cancellationToken);

    public Task<GmailMessage> GetMessageAsync(string id, MessageFormat format = MessageFormat.Full, CancellationToken cancellationToken = default) =>
        FetchAsync<GmailMessage>(GetMessageCall(id, format), cancellationToken);

    public Task<GmailMessage> ModifyMessageAsync(string id, ModifyLabels change, CancellationToken cancellationToken = default) =>
        FetchAsync<GmailMessage>(ModifyMessageCall(id, change), cancellationToken);

    /// <summary>Up to 1,000 ids per call.</summary>
    public async Task BatchModifyMessagesAsync(IReadOnlyList<string> ids, ModifyLabels change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(change);
        if (ids.Count is 0 or > 1_000)
        {
            throw GmailException.InvalidArgument("batchModify takes 1 to 1000 ids");
        }

        var body = new BatchModifyBody { AddLabelIds = change.AddLabelIds, Ids = ids, RemoveLabelIds = change.RemoveLabelIds };
        await PerformAsync(
            Call.ForGmail(
                "users.messages.batchModify",
                "POST",
                "/messages/batchModify",
                GmailCost.MessagesBatchModify,
                body: GmailJson.Serialize(body)),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends an RFC 822 message. Never retried on an API answer: the sync decides after looking for <c>rfc822msgid:</c>.</summary>
    public Task<GmailMessage> SendMessageAsync(byte[] rfc822, string? threadId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rfc822);
        var body = new RawMessageBody { Raw = Base64Url.Encode(rfc822), ThreadId = threadId };
        return FetchAsync<GmailMessage>(
            Call.ForGmail("users.messages.send", "POST", "/messages/send", GmailCost.MessagesSend, RetryClass.Send, body: GmailJson.Serialize(body)),
            cancellationToken);
    }

    public Task<GmailMessage> InsertMessageAsync(
        byte[] rfc822,
        IReadOnlyList<string>? labelIds = null,
        string? internalDateSource = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rfc822);
        var body = new RawMessageBody
        {
            Raw = Base64Url.Encode(rfc822),
            LabelIds = labelIds is { Count: > 0 } ? [.. labelIds] : null,
        };
        List<KeyValuePair<string, string?>> query = [];
        if (internalDateSource is not null)
        {
            query.Add(Call.Item("internalDateSource", internalDateSource));
        }

        return FetchAsync<GmailMessage>(
            Call.ForGmail(
                "users.messages.insert",
                "POST",
                "/messages/insert",
                GmailCost.MessagesInsert,
                RetryClass.Create,
                query,
                GmailJson.Serialize(body)),
            cancellationToken);
    }

    public Task<GmailMessage> TrashMessageAsync(string id, CancellationToken cancellationToken = default) =>
        FetchAsync<GmailMessage>(TrashMessageCall(id), cancellationToken);

    public Task<GmailMessage> UntrashMessageAsync(string id, CancellationToken cancellationToken = default) =>
        FetchAsync<GmailMessage>(UntrashMessageCall(id), cancellationToken);

    public Task<MessagePartBody> GetAttachmentAsync(string messageId, string attachmentId, CancellationToken cancellationToken = default) =>
        FetchAsync<MessagePartBody>(AttachmentCall(messageId, attachmentId), cancellationToken);

    // MARK: Drafts

    public Task<DraftList> ListDraftsAsync(int? maxResults = null, string? pageToken = null, CancellationToken cancellationToken = default)
    {
        List<KeyValuePair<string, string?>> query = [];
        if (maxResults is { } max)
        {
            query.Add(Call.Item("maxResults", max.ToString(CultureInfo.InvariantCulture)));
        }

        if (pageToken is not null)
        {
            query.Add(Call.Item("pageToken", pageToken));
        }

        return FetchAsync<DraftList>(Call.ForGmail("users.drafts.list", "GET", "/drafts", GmailCost.DraftsList, query: query), cancellationToken);
    }

    public Task<GmailDraft> GetDraftAsync(string id, MessageFormat format = MessageFormat.Full, CancellationToken cancellationToken = default) =>
        FetchAsync<GmailDraft>(
            Call.ForGmail(
                "users.drafts.get",
                "GET",
                $"/drafts/{Segment(id)}",
                GmailCost.DraftsGetFor(format),
                query: [Call.Item("format", format.Wire())]),
            cancellationToken);

    public Task<GmailDraft> CreateDraftAsync(byte[] rfc822, string? threadId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rfc822);
        var body = new DraftBody { Message = new RawMessageBody { Raw = Base64Url.Encode(rfc822), ThreadId = threadId } };
        return FetchAsync<GmailDraft>(
            Call.ForGmail("users.drafts.create", "POST", "/drafts", GmailCost.DraftsCreate, RetryClass.Create, body: GmailJson.Serialize(body)),
            cancellationToken);
    }

    public Task<GmailDraft> UpdateDraftAsync(string id, byte[] rfc822, string? threadId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rfc822);
        var body = new DraftBody { Message = new RawMessageBody { Raw = Base64Url.Encode(rfc822), ThreadId = threadId } };
        return FetchAsync<GmailDraft>(
            Call.ForGmail("users.drafts.update", "PUT", $"/drafts/{Segment(id)}", GmailCost.DraftsUpdate, body: GmailJson.Serialize(body)),
            cancellationToken);
    }

    public Task<GmailMessage> SendDraftAsync(string id, CancellationToken cancellationToken = default) =>
        FetchAsync<GmailMessage>(
            Call.ForGmail(
                "users.drafts.send",
                "POST",
                "/drafts/send",
                GmailCost.DraftsSend,
                RetryClass.Send,
                body: GmailJson.Serialize(new DraftSendBody { Id = id })),
            cancellationToken);

    public async Task DeleteDraftAsync(string id, CancellationToken cancellationToken = default) =>
        await PerformAsync(Call.ForGmail("users.drafts.delete", "DELETE", $"/drafts/{Segment(id)}", GmailCost.DraftsDelete), cancellationToken)
            .ConfigureAwait(false);

    // MARK: History

    /// <summary>Throws <see cref="GmailErrorKind.HistoryExpired"/> on 404: <c>startHistoryId</c> is too old and the caller must resync.</summary>
    public async Task<HistoryPage> ListHistoryAsync(
        string startHistoryId,
        HistoryParams? parameters = null,
        CancellationToken cancellationToken = default)
    {
        var options = parameters ?? HistoryParams.ForSync;
        if (options.MaxResults is { } max && max is < 1 or > 500)
        {
            throw GmailException.InvalidArgument("history maxResults must be 1...500");
        }

        List<KeyValuePair<string, string?>> query = [Call.Item("startHistoryId", startHistoryId)];
        if (options.MaxResults is { } results)
        {
            query.Add(Call.Item("maxResults", results.ToString(CultureInfo.InvariantCulture)));
        }

        if (options.PageToken is not null)
        {
            query.Add(Call.Item("pageToken", options.PageToken));
        }

        if (options.LabelId is not null)
        {
            query.Add(Call.Item("labelId", options.LabelId));
        }

        query.AddRange(options.HistoryTypes.Select(type => Call.Item("historyTypes", type.Wire())));
        try
        {
            return await FetchAsync<HistoryPage>(
                Call.ForGmail("users.history.list", "GET", "/history", GmailCost.HistoryList, query: query),
                cancellationToken).ConfigureAwait(false);
        }
        catch (GmailException error) when (error is { Kind: GmailErrorKind.Api, Status: 404 })
        {
            throw GmailException.HistoryExpired();
        }
    }

    // MARK: Labels

    public async Task<IReadOnlyList<GmailLabel>> ListLabelsAsync(CancellationToken cancellationToken = default) =>
        (await FetchAsync<LabelList>(Call.ForGmail("users.labels.list", "GET", "/labels", GmailCost.LabelsList), cancellationToken)
            .ConfigureAwait(false)).Labels;

    public Task<GmailLabel> GetLabelAsync(string id, CancellationToken cancellationToken = default) =>
        FetchAsync<GmailLabel>(Call.ForGmail("users.labels.get", "GET", $"/labels/{Segment(id)}", GmailCost.LabelsGet), cancellationToken);

    public Task<GmailLabel> CreateLabelAsync(GmailLabel label, CancellationToken cancellationToken = default) =>
        FetchAsync<GmailLabel>(
            Call.ForGmail("users.labels.create", "POST", "/labels", GmailCost.LabelsWrite, RetryClass.Create, body: GmailJson.Serialize(label)),
            cancellationToken);

    public Task<GmailLabel> UpdateLabelAsync(GmailLabel label, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(label);
        if (label.Id is not { } id)
        {
            throw GmailException.InvalidArgument("updateLabel needs a label id");
        }

        return FetchAsync<GmailLabel>(
            Call.ForGmail("users.labels.update", "PUT", $"/labels/{Segment(id)}", GmailCost.LabelsWrite, body: GmailJson.Serialize(label)),
            cancellationToken);
    }

    public async Task DeleteLabelAsync(string id, CancellationToken cancellationToken = default) =>
        await PerformAsync(Call.ForGmail("users.labels.delete", "DELETE", $"/labels/{Segment(id)}", GmailCost.LabelsWrite), cancellationToken)
            .ConfigureAwait(false);

    // MARK: Settings

    public async Task<IReadOnlyList<GmailFilter>> ListFiltersAsync(CancellationToken cancellationToken = default) =>
        (await FetchAsync<FilterList>(
            Call.ForGmail("users.settings.filters.list", "GET", "/settings/filters", GmailCost.FiltersList),
            cancellationToken).ConfigureAwait(false)).Filter;

    public Task<GmailFilter> CreateFilterAsync(GmailFilter filter, CancellationToken cancellationToken = default) =>
        FetchAsync<GmailFilter>(
            Call.ForGmail(
                "users.settings.filters.create",
                "POST",
                "/settings/filters",
                GmailCost.FiltersWrite,
                RetryClass.Create,
                body: GmailJson.Serialize(filter)),
            cancellationToken);

    public async Task DeleteFilterAsync(string id, CancellationToken cancellationToken = default) =>
        await PerformAsync(
            Call.ForGmail("users.settings.filters.delete", "DELETE", $"/settings/filters/{Segment(id)}", GmailCost.FiltersWrite),
            cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<SendAs>> ListSendAsAsync(CancellationToken cancellationToken = default) =>
        (await FetchAsync<SendAsList>(
            Call.ForGmail("users.settings.sendAs.list", "GET", "/settings/sendAs", GmailCost.SendAsList),
            cancellationToken).ConfigureAwait(false)).SendAs;

    // MARK: Push

    public Task<WatchResponse> WatchAsync(WatchRequest request, CancellationToken cancellationToken = default) =>
        FetchAsync<WatchResponse>(
            Call.ForGmail("users.watch", "POST", "/watch", GmailCost.Watch, body: GmailJson.Serialize(request)),
            cancellationToken);

    public async Task StopWatchAsync(CancellationToken cancellationToken = default) =>
        await PerformAsync(Call.ForGmail("users.stop", "POST", "/stop", GmailCost.Stop), cancellationToken).ConfigureAwait(false);

    // MARK: Call builders (shared with batch)

    internal static Call GetMessageCall(string id, MessageFormat format) =>
        Call.ForGmail(
            "users.messages.get",
            "GET",
            $"/messages/{Segment(id)}",
            GmailCost.MessagesGetFor(format),
            query: [Call.Item("format", format.Wire())]);

    /// <summary><c>format</c>, and for <c>metadata</c> the headers wanted (nothing else comes back, so the answers stay small).</summary>
    internal static List<KeyValuePair<string, string?>> FormatQuery(MessageFormat format, IReadOnlyList<string> headers)
    {
        List<KeyValuePair<string, string?>> query = [Call.Item("format", format.Wire())];
        if (format == MessageFormat.Metadata)
        {
            query.AddRange(headers.Select(header => Call.Item("metadataHeaders", header)));
        }

        return query;
    }

    internal static Call GetThreadCall(string id, MessageFormat format, IReadOnlyList<string>? headers = null) =>
        Call.ForGmail(
            "users.threads.get",
            "GET",
            $"/threads/{Segment(id)}",
            GmailCost.ThreadsGetFor(format),
            query: FormatQuery(format, headers ?? []));

    internal static Call ModifyMessageCall(string id, ModifyLabels change) =>
        Call.ForGmail("users.messages.modify", "POST", $"/messages/{Segment(id)}/modify", GmailCost.MessagesModify, body: GmailJson.Serialize(change));

    internal static Call TrashMessageCall(string id) =>
        Call.ForGmail("users.messages.trash", "POST", $"/messages/{Segment(id)}/trash", GmailCost.MessagesTrash);

    internal static Call UntrashMessageCall(string id) =>
        Call.ForGmail("users.messages.untrash", "POST", $"/messages/{Segment(id)}/untrash", GmailCost.MessagesUntrash);

    internal static Call AttachmentCall(string messageId, string attachmentId) =>
        Call.ForGmail(
            "users.messages.attachments.get",
            "GET",
            $"/messages/{Segment(messageId)}/attachments/{Segment(attachmentId)}",
            GmailCost.AttachmentsGet);
}
