using GNative.Core.Gmail;
using static GNative.Core.Tests.Gmail.TestHelpers;

namespace GNative.Core.Tests.Gmail;

/// <summary>Ports <c>EndpointTests.swift</c>.</summary>
public class EndpointTests
{
    [Fact]
    public async Task ProfileParsesAndSendsBearer()
    {
        var test = MakeClient(_ => StubResponse.Json("{\"emailAddress\":\"a@example.test\",\"messagesTotal\":10,\"threadsTotal\":4,\"historyId\":\"123\"}"));
        var profile = await test.Client.GetProfileAsync();
        Assert.Equal("a@example.test", profile.EmailAddress);
        Assert.Equal("123", profile.HistoryId);
        var request = Assert.Single(test.Server.Requests);
        Assert.Equal("/gmail/v1/users/me/profile", request.Path);
        Assert.Equal("Bearer token-1", request.Headers["Authorization"]);
        Assert.Equal(GmailCost.GetProfile, test.Client.UnitsCharged);
    }

    [Fact]
    public async Task ListThreadsEncodesQueryStrictly()
    {
        var test = MakeClient(_ => StubResponse.Json("{\"threads\":[{\"id\":\"t1\",\"snippet\":\"hi\",\"historyId\":\"9\"}],\"nextPageToken\":\"n\"}"));
        var list = await test.Client.ListThreadsAsync(new ListParams
        {
            Query = "from:a+b@x.test label:\"my label\"",
            LabelIds = ["INBOX", "UNREAD"],
            MaxResults = 50,
        });
        Assert.Equal(["t1"], list.Threads.Select(thread => thread.Id));
        Assert.Equal("n", list.NextPageToken);
        var query = test.Server.Requests[0].Query;
        Assert.Contains("q=from%3Aa%2Bb%40x.test%20label%3A%22my%20label%22", query);
        Assert.Contains("labelIds=INBOX&labelIds=UNREAD", query);
        Assert.Contains("maxResults=50", query);
    }

    [Fact]
    public async Task EmptyListsDecodeAsEmpty()
    {
        var test = MakeClient(_ => StubResponse.Json("{\"resultSizeEstimate\":0}"));
        Assert.Empty((await test.Client.ListMessagesAsync()).Messages);
        Assert.Empty((await test.Client.ListThreadsAsync()).Threads);
    }

    [Fact]
    public async Task GetMessageParsesPayloadAndInternalDate()
    {
        const string json = """
            {"id":"m1","threadId":"t1","labelIds":["INBOX"],"snippet":"s","historyId":"77","internalDate":"1700000000000",
             "sizeEstimate":321,"payload":{"mimeType":"multipart/alternative","headers":[{"name":"Subject","value":"Hello"}],
             "parts":[{"partId":"0","mimeType":"text/plain","body":{"size":2,"data":"aGk"}},
                      {"partId":"1","mimeType":"application/pdf","filename":"a.pdf","body":{"attachmentId":"att1","size":10}}]}}
            """;
        var test = MakeClient(_ => StubResponse.Json(json));
        var message = await test.Client.GetMessageAsync("m1");
        Assert.Equal(1_700_000_000_000, message.InternalDate);
        Assert.Equal("Hello", message.Payload?.Header("subject"));
        Assert.Equal("hi"u8.ToArray(), message.Payload?.Parts?[0].Body?.DecodedData);
        Assert.Equal("att1", message.Payload?.Parts?[1].Body?.AttachmentId);
        Assert.Equal("format=full", test.Server.Requests[0].Query);
    }

    [Fact]
    public async Task ModifyAndBatchModifySendBodies()
    {
        var test = MakeClient(request => request.Path.EndsWith("batchModify", StringComparison.Ordinal)
            ? new StubResponse(204)
            : StubResponse.Json("{\"id\":\"m1\"}"));
        await test.Client.ModifyMessageAsync("m1", ModifyLabels.Of(add: ["STARRED"], remove: ["UNREAD"]));
        await test.Client.BatchModifyMessagesAsync(["a", "b"], ModifyLabels.Of(remove: ["INBOX"]));
        var requests = test.Server.Requests;
        Assert.Equal("POST", requests[0].Method);
        Assert.Equal("/gmail/v1/users/me/messages/m1/modify", requests[0].Path);
        Assert.Equal("{\"addLabelIds\":[\"STARRED\"],\"removeLabelIds\":[\"UNREAD\"]}", requests[0].BodyText);
        Assert.Equal("{\"addLabelIds\":[],\"ids\":[\"a\",\"b\"],\"removeLabelIds\":[\"INBOX\"]}", requests[1].BodyText);
        Assert.Equal("application/json", requests[0].Headers["Content-Type"]);
        await Fails(() => test.Client.BatchModifyMessagesAsync([], new ModifyLabels()));
        await Fails(() => test.Client.BatchModifyMessagesAsync(Enumerable.Range(0, 1_001).Select(i => "m" + i).ToList(), new ModifyLabels()));
    }

    [Fact]
    public async Task SendUsesBase64UrlRawAndThread()
    {
        var test = MakeClient(_ => StubResponse.Json("{\"id\":\"sent1\",\"threadId\":\"t1\"}"));
        var message = await test.Client.SendMessageAsync([0xFB, 0xFF, 0xFE], "t1");
        Assert.Equal("sent1", message.Id);
        var request = test.Server.Requests[0];
        Assert.Equal("/gmail/v1/users/me/messages/send", request.Path);
        Assert.Equal("{\"raw\":\"-__-\",\"threadId\":\"t1\"}", request.BodyText);
        Assert.Equal(GmailCost.MessagesSend, test.Client.UnitsCharged);
    }

    [Fact]
    public async Task InsertTrashUntrashAttachment()
    {
        var test = MakeClient(request => request.Path.EndsWith("attachments/att1", StringComparison.Ordinal)
            ? StubResponse.Json("{\"size\":3,\"data\":\"YWJj\"}")
            : StubResponse.Json("{\"id\":\"m1\"}"));
        await test.Client.InsertMessageAsync("x"u8.ToArray(), ["INBOX"], "dateHeader");
        await test.Client.TrashMessageAsync("m1");
        await test.Client.UntrashMessageAsync("m1");
        var attachment = await test.Client.GetAttachmentAsync("m1", "att1");
        Assert.Equal("abc"u8.ToArray(), attachment.DecodedData);
        Assert.Equal(
            [
                "/gmail/v1/users/me/messages/insert",
                "/gmail/v1/users/me/messages/m1/trash",
                "/gmail/v1/users/me/messages/m1/untrash",
                "/gmail/v1/users/me/messages/m1/attachments/att1",
            ],
            test.Server.Requests.Select(request => request.Path));
        Assert.Equal("internalDateSource=dateHeader", test.Server.Requests[0].Query);
        Assert.Equal("{\"labelIds\":[\"INBOX\"],\"raw\":\"eA\"}", test.Server.Requests[0].BodyText);
    }

    [Fact]
    public async Task DraftsLifecycle()
    {
        var test = MakeClient(request => (request.Method, request.Path) switch
        {
            ("GET", "/gmail/v1/users/me/drafts") => StubResponse.Json("{\"drafts\":[{\"id\":\"d1\",\"message\":{\"id\":\"m1\"}}]}"),
            ("DELETE", _) => new StubResponse(204),
            _ => StubResponse.Json("{\"id\":\"d1\",\"message\":{\"id\":\"m1\"}}"),
        });
        Assert.Equal(["d1"], (await test.Client.ListDraftsAsync()).Drafts.Select(draft => draft.Id));
        Assert.Equal("m1", (await test.Client.GetDraftAsync("d1")).Message?.Id);
        Assert.Equal("d1", (await test.Client.CreateDraftAsync("a"u8.ToArray())).Id);
        Assert.Equal("d1", (await test.Client.UpdateDraftAsync("d1", "a"u8.ToArray())).Id);
        await test.Client.SendDraftAsync("d1");
        await test.Client.DeleteDraftAsync("d1");
        var calls = test.Server.Requests.Select(request => $"{request.Method} {request.Path}").ToList();
        Assert.Contains("PUT /gmail/v1/users/me/drafts/d1", calls);
        Assert.Contains("POST /gmail/v1/users/me/drafts/send", calls);
        Assert.Equal("{\"id\":\"d1\"}", test.Server.Requests[4].BodyText);
    }

    [Fact]
    public async Task LabelsFiltersAndSendAs()
    {
        var test = MakeClient(request =>
        {
            if (request.Path == "/gmail/v1/users/me/labels" && request.Method == "GET")
            {
                return StubResponse.Json("{\"labels\":[{\"id\":\"INBOX\",\"name\":\"INBOX\",\"type\":\"system\",\"messagesUnread\":3}]}");
            }

            if (request.Path == "/gmail/v1/users/me/settings/filters" && request.Method == "GET")
            {
                return StubResponse.Json("{\"filter\":[{\"id\":\"f1\",\"criteria\":{\"from\":\"x@y.test\"},\"action\":{\"addLabelIds\":[\"L1\"]}}]}");
            }

            if (request.Path == "/gmail/v1/users/me/settings/sendAs")
            {
                return StubResponse.Json("{\"sendAs\":[{\"sendAsEmail\":\"a@example.test\",\"isPrimary\":true,\"displayName\":\"A\"}]}");
            }

            return request.Method == "DELETE" ? new StubResponse(204) : StubResponse.Json("{\"id\":\"L1\",\"name\":\"Work\"}");
        });
        var labels = await test.Client.ListLabelsAsync();
        Assert.Equal(3, labels[0].MessagesUnread);
        Assert.Equal("L1", (await test.Client.CreateLabelAsync(new GmailLabel { Name = "Work" })).Id);
        Assert.Equal("Work", (await test.Client.UpdateLabelAsync(new GmailLabel { Id = "L1", Name = "Work" })).Name);
        await Fails(() => test.Client.UpdateLabelAsync(new GmailLabel { Name = "NoID" }));
        await test.Client.DeleteLabelAsync("L1");
        var filters = await test.Client.ListFiltersAsync();
        Assert.Equal(["L1"], filters[0].Action?.AddLabelIds);
        var created = await test.Client.CreateFilterAsync(new GmailFilter
        {
            Criteria = new FilterCriteria { From = "x@y.test" },
            Action = new FilterAction { AddLabelIds = ["L1"] },
        });
        Assert.Equal("L1", created.Id);
        await test.Client.DeleteFilterAsync("f1");
        var sendAs = await test.Client.ListSendAsAsync();
        Assert.True(sendAs[0].IsPrimary);
    }

    [Fact]
    public async Task WatchAndStop()
    {
        var test = MakeClient(request => request.Path.EndsWith("/watch", StringComparison.Ordinal)
            ? StubResponse.Json("{\"historyId\":\"55\",\"expiration\":\"1700000000000\"}")
            : new StubResponse(204));
        var response = await test.Client.WatchAsync(new WatchRequest { TopicName = "projects/p/topics/t", LabelIds = ["INBOX"] });
        Assert.Equal("55", response.HistoryId);
        await test.Client.StopWatchAsync();
        Assert.Equal(["/gmail/v1/users/me/watch", "/gmail/v1/users/me/stop"], test.Server.Requests.Select(request => request.Path));

        // The Swift client escapes "/" as "\/" (Foundation); System.Text.Json does not. Both are valid JSON for Google.
        Assert.Equal("{\"labelIds\":[\"INBOX\"],\"topicName\":\"projects/p/topics/t\"}", test.Server.Requests[0].BodyText);
    }

    [Fact]
    public async Task HistoryParsesRecords()
    {
        const string json = """
            {"history":[{"id":"1","messagesAdded":[{"message":{"id":"m1","threadId":"t1"}}],
             "labelsAdded":[{"message":{"id":"m2"},"labelIds":["STARRED"]}]}],"historyId":"99","nextPageToken":"p2"}
            """;
        var test = MakeClient(_ => StubResponse.Json(json));
        var page = await test.Client.ListHistoryAsync("50");
        Assert.Equal("m1", page.History[0].MessagesAdded?[0].Message.Id);
        Assert.Equal(["STARRED"], page.History[0].LabelsAdded?[0].LabelIds);
        Assert.Equal("99", page.HistoryId);
        var query = test.Server.Requests[0].Query;
        Assert.Contains("startHistoryId=50", query);
        Assert.Contains("maxResults=500", query);
        Assert.Contains("historyTypes=messageAdded&historyTypes=messageDeleted&historyTypes=labelAdded&historyTypes=labelRemoved", query);
    }

    [Fact]
    public async Task History404BecomesResync()
    {
        var test = MakeClient(_ => StubResponse.Json(ErrorBody(404, "notFound"), 404));
        var error = await Fails(() => test.Client.ListHistoryAsync("1"));
        Assert.Equal(GmailErrorKind.HistoryExpired, error.Kind);
        Assert.Single(test.Server.Requests);
    }

    [Fact]
    public async Task HistoryRejectsBadPageSize()
    {
        var test = MakeClient(_ => StubResponse.Json("{}"));
        var error = await Fails(() => test.Client.ListHistoryAsync("1", new HistoryParams { MaxResults = 501 }));
        Assert.Equal(GmailErrorKind.InvalidArgument, error.Kind);
        Assert.Empty(test.Server.Requests);
    }

    [Fact]
    public async Task PeopleConnectionsAndOtherContacts()
    {
        const string connectionsJson = """
            {"connections":[{"resourceName":"people/c1","names":[{"displayName":"Ana"}],"emailAddresses":[{"value":"ana@example.test"}]}],
             "nextSyncToken":"s1"}
            """;
        const string otherJson = """
            {"otherContacts":[{"resourceName":"otherContacts/o1","emailAddresses":[{"value":"o@example.test"}]}],"nextPageToken":"p"}
            """;
        var test = MakeClient(request => request.Path.EndsWith("connections", StringComparison.Ordinal)
            ? StubResponse.Json(connectionsJson)
            : StubResponse.Json(otherJson));
        var connections = await test.Client.ListConnectionsAsync(100);
        Assert.Equal("Ana", connections.Contacts[0].Names?[0].DisplayName);
        Assert.Equal("s1", connections.NextSyncToken);
        var others = await test.Client.ListOtherContactsAsync();
        Assert.Equal("o@example.test", others.Contacts[0].EmailAddresses?[0].Value);
        Assert.Equal("p", others.NextPageToken);
        var first = test.Server.Requests[0];
        Assert.Equal("people.googleapis.com", first.Url.Host);
        Assert.Equal("/v1/people/me/connections", first.Path);
        Assert.Contains("personFields=names%2CemailAddresses%2Cphotos", first.Query);
        Assert.Equal("/v1/otherContacts", test.Server.Requests[1].Path);
        Assert.Contains("readMask=", test.Server.Requests[1].Query);
        Assert.Equal(0, test.Client.UnitsCharged);
    }

    [Fact]
    public async Task MalformedBodyIsDecodingError()
    {
        var test = MakeClient(_ => StubResponse.Json("[1,2]"));
        var error = await Fails(() => test.Client.GetProfileAsync());
        Assert.Equal(GmailErrorKind.Decoding, error.Kind);
    }

    [Fact]
    public async Task ABodyWithoutARequiredFieldIsADecodingError()
    {
        var test = MakeClient(_ => StubResponse.Json("{\"threadId\":\"t1\"}"));
        var error = await Fails(() => test.Client.GetMessageAsync("m1"));
        Assert.Equal(GmailErrorKind.Decoding, error.Kind);
    }

    [Fact]
    public async Task AnAccessTokenFailureIsAnAuthErrorThatCarriesTransience()
    {
        var test = new GmailClient(new ThrowingTokens(transient: true), new HttpClient(new StubHandler(_ => new StubResponse())), retry: RetryPolicy.None);
        var error = await Fails(() => test.GetProfileAsync());
        Assert.Equal(GmailErrorKind.Auth, error.Kind);
        Assert.True(error.IsTransient);
        Assert.Equal(Failure.NeverSent, error.Failure);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
    }

    private sealed class ThrowingTokens(bool transient) : IAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken) => throw new Flaky(transient);

        public void InvalidateAccessToken()
        {
        }
    }

    private sealed class Flaky(bool transient) : Exception("secret detail"), ITransientFailure
    {
        public bool IsTransient { get; } = transient;
    }
}
