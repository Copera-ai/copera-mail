using System.Text;
using GNative.Core.Gmail;
using static GNative.Core.Tests.Gmail.TestHelpers;

namespace GNative.Core.Tests.Gmail;

/// <summary>Ports <c>BatchTests.swift</c>.</summary>
public class BatchTests
{
    private const string Boundary = "batch_TESTBOUNDARY";

    /// <summary>A multipart/mixed batch answer; <paramref name="parts"/> are (item index, status, json body).</summary>
    private static StubResponse BatchAnswer(params (int Index, int Status, string Json)[] parts)
    {
        var text = new StringBuilder();
        foreach (var (index, status, json) in parts)
        {
            var reason = status == 200 ? "OK" : "Error";
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"--{Boundary}\r\nContent-Type: application/http\r\nContent-ID: <response-item{index}@gn.batch>\r\n\r\n");
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json; charset=UTF-8\r\n\r\n{json}\r\n");
        }

        text.Append($"--{Boundary}--\r\n");
        return new StubResponse(
            200,
            new Dictionary<string, string> { ["Content-Type"] = $"multipart/mixed; boundary={Boundary}" },
            Encoding.UTF8.GetBytes(text.ToString()));
    }

    private static List<string> ContentIds(RecordedRequest request) =>
        request.BodyText.Split("\r\n")
            .Where(line => line.StartsWith("Content-ID:", StringComparison.Ordinal))
            .Select(line => line.Replace("Content-ID: <", string.Empty, StringComparison.Ordinal).Replace(">", string.Empty, StringComparison.Ordinal))
            .ToList();

    [Fact]
    public async Task BuildsMultipartRequestWithOneHttpPartPerCall()
    {
        var test = MakeClient(_ => BatchAnswer((0, 200, "{\"id\":\"a\"}"), (1, 200, "{\"id\":\"b\"}")));
        await test.Client.BatchAsync(
        [
            BatchCall.GetMessage("a", MessageFormat.Metadata),
            BatchCall.ModifyMessage("b", ModifyLabels.Of(remove: ["UNREAD"])),
        ]);
        var request = test.Server.Requests[0];
        Assert.Equal("POST", request.Method);
        Assert.Equal("/batch/gmail/v1", request.Path);
        var contentType = request.Headers["Content-Type"];
        Assert.StartsWith("multipart/mixed; boundary=", contentType, StringComparison.Ordinal);
        var sent = contentType.Split("boundary=")[1];
        var body = request.BodyText;
        var firstPart = $"--{sent}\r\nContent-Type: application/http\r\nContent-ID: <item0@gn.batch>\r\n\r\n"
            + "GET /gmail/v1/users/me/messages/a?format=metadata\r\n";
        var secondPart = "Content-ID: <item1@gn.batch>\r\n\r\nPOST /gmail/v1/users/me/messages/b/modify\r\n"
            + "Content-Type: application/json\r\n\r\n{\"addLabelIds\":[],\"removeLabelIds\":[\"UNREAD\"]}";
        Assert.Contains(firstPart, body, StringComparison.Ordinal);
        Assert.Contains(secondPart, body, StringComparison.Ordinal);
        Assert.EndsWith($"--{sent}--\r\n", body, StringComparison.Ordinal);
        Assert.Equal(GmailCost.MessagesGet + GmailCost.MessagesModify, test.Client.UnitsCharged);
    }

    [Fact]
    public async Task MatchesOutOfOrderAnswersByContentId()
    {
        var test = MakeClient(_ => BatchAnswer(
            (2, 200, "{\"id\":\"third\"}"),
            (0, 200, "{\"id\":\"first\"}"),
            (1, 404, ErrorBody(404, "notFound"))));
        var results = await test.Client.BatchGetMessagesAsync(["x", "y", "z"]);
        Assert.Equal("first", results[0].Get().Id);
        Assert.Equal(404, results[1].Error?.Status);
        Assert.Equal("third", results[2].Get().Id);
        Assert.Single(test.Server.Requests);
    }

    [Fact]
    public async Task ParsesPrettyPrintedBodiesWithBlankLines()
    {
        const string pretty = "{\n  \"id\": \"m1\",\n\n  \"snippet\": \"a\\nb\"\n}";
        var test = MakeClient(_ => BatchAnswer((0, 200, pretty)));
        var results = await test.Client.BatchGetMessagesAsync(["m1"]);
        Assert.Equal("a\nb", results[0].Get().Snippet);
    }

    [Fact]
    public async Task RetriesOnlyThePartsThatFailedRetryably()
    {
        var calls = new CallCounter();
        var test = MakeClient(request =>
        {
            if (calls.Next() == 0)
            {
                return BatchAnswer(
                    (0, 200, "{\"id\":\"ok\"}"),
                    (1, 429, ErrorBody(429, "rateLimitExceeded")),
                    (2, 404, ErrorBody(404, "notFound")),
                    (3, 503, ErrorBody(503, "backendError")));
            }

            // Second POST carries only the two retryable parts, renumbered from item0.
            Assert.Equal(["item0@gn.batch", "item1@gn.batch"], ContentIds(request));
            return BatchAnswer((0, 200, "{\"id\":\"b\"}"), (1, 200, "{\"id\":\"d\"}"));
        });
        var results = await test.Client.BatchGetMessagesAsync(["a", "b", "c", "d"]);
        Assert.Equal("ok", results[0].Get().Id);
        Assert.Equal("b", results[1].Get().Id);
        Assert.Equal(404, results[2].Error?.Status);
        Assert.Equal("d", results[3].Get().Id);
        Assert.Equal(2, test.Server.Requests.Count);
        Assert.Equal([1d], test.Clock.Sleeps);
        Assert.Contains("/messages/b?format=full", test.Server.Requests[1].BodyText, StringComparison.Ordinal);
        Assert.Contains("/messages/d?format=full", test.Server.Requests[1].BodyText, StringComparison.Ordinal);
        Assert.Equal(6 * GmailCost.MessagesGetFor(MessageFormat.Full), test.Client.UnitsCharged);
    }

    [Fact]
    public async Task PartFailureSurvivesWhenRetriesRunOut()
    {
        var test = MakeClient(
            _ => BatchAnswer((0, 429, ErrorBody(429, "rateLimitExceeded"))),
            new RetryPolicy { MaxRetries = 2, Jitter = false });
        var results = await test.Client.BatchGetMessagesAsync(["a"]);
        Assert.Equal(429, results[0].Error?.Status);
        Assert.Equal(3, test.Server.Requests.Count);
    }

    [Fact]
    public async Task WholeBatchPostIsRetriedOn5xx()
    {
        var test = MakeClient(StubHandler.Sequence(
            StubResponse.Json(ErrorBody(503, "backendError"), 503),
            BatchAnswer((0, 200, "{\"id\":\"a\"}"))));
        var results = await test.Client.BatchGetMessagesAsync(["a"]);
        Assert.Equal("a", results[0].Get().Id);
        Assert.Equal(2, test.Server.Requests.Count);
        Assert.Equal([1d], test.Clock.Sleeps);
    }

    [Fact]
    public async Task UnauthorizedPartsRenewTheTokenOnceAndRepeat()
    {
        // Shape of a Google batch part answering 401 (no Authorization on the part).
        var calls = new CallCounter();
        var test = MakeClient(_ => calls.Next() == 0
            ? BatchAnswer((0, 401, ErrorBody(401, "required", "Login Required.")))
            : BatchAnswer((0, 200, "{\"id\":\"a\"}")));
        var results = await test.Client.BatchGetMessagesAsync(["a"]);
        Assert.Equal("a", results[0].Get().Id);
        Assert.Equal(1, test.Tokens.Invalidations);
        Assert.Empty(test.Clock.Sleeps);
        Assert.Equal(["Bearer token-1", "Bearer token-2"], test.Server.Requests.Select(request => request.Headers["Authorization"]));
    }

    [Fact]
    public async Task ChunksAtFiftyCalls()
    {
        var test = MakeClient(request =>
        {
            var count = ContentIds(request).Count;
            return BatchAnswer(Enumerable.Range(0, count).Select(i => (i, 200, $"{{\"id\":\"m{i}\"}}")).ToArray());
        });
        var results = await test.Client.BatchGetMessagesAsync(Enumerable.Range(0, 120).Select(i => "id" + i).ToList());
        Assert.Equal(120, results.Count);
        Assert.Equal([50, 50, 20], test.Server.Requests.Select(request => ContentIds(request).Count));
        Assert.Equal(120 * GmailCost.MessagesGetFor(MessageFormat.Full), test.Client.UnitsCharged);
    }

    [Fact]
    public async Task MissingPartBecomesBatchError()
    {
        var test = MakeClient(_ => BatchAnswer((0, 200, "{\"id\":\"a\"}")));
        var results = await test.Client.BatchGetMessagesAsync(["a", "b"]);
        Assert.Equal("a", results[0].Get().Id);
        Assert.Equal(GmailErrorKind.Batch, results[1].Error?.Kind);
    }

    [Fact]
    public void ParserHandlesBoundaryQuotingAndLfOnly()
    {
        Assert.Equal("abc", BatchCodec.Boundary("multipart/mixed; boundary=\"abc\""));
        const string text = "--b\nContent-Type: application/http\nContent-ID: <response-item0@gn.batch>\n\nHTTP/1.1 200 OK\nETag: \"x\"\n\n{\"a\":1}\n--b--\n";
        var parts = BatchCodec.Parse(Encoding.UTF8.GetBytes(text), "b");
        var part = Assert.Single(parts);
        Assert.Equal("item0@gn.batch", part.ContentId);
        Assert.Equal(200, part.Status);
        Assert.Equal("\"x\"", part.Headers["etag"]);
    }

    [Fact]
    public async Task AnUndecodablePartIsAnErrorForThatPartOnly()
    {
        var test = MakeClient(_ => BatchAnswer((0, 200, "{\"id\":\"a\"}"), (1, 200, "[]")));
        var results = await test.Client.BatchGetMessagesAsync(["a", "b"]);
        Assert.True(results[0].IsSuccess);
        Assert.Equal(GmailErrorKind.Decoding, results[1].Error?.Kind);
    }
}
