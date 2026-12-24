using System.Text;

namespace GNative.Core.Gmail;

/// <summary>One call inside a batch. Only idempotent calls are offered, since a batch retries its failed parts.</summary>
public sealed class BatchCall
{
    private BatchCall(Call call) => Call = call;

    internal Call Call { get; }

    public static BatchCall GetMessage(string id, MessageFormat format = MessageFormat.Full) => new(GmailClient.GetMessageCall(id, format));

    public static BatchCall GetThread(string id, MessageFormat format = MessageFormat.Full) => new(GmailClient.GetThreadCall(id, format));

    public static BatchCall ModifyMessage(string id, ModifyLabels change) => new(GmailClient.ModifyMessageCall(id, change));

    public static BatchCall TrashMessage(string id) => new(GmailClient.TrashMessageCall(id));

    public static BatchCall UntrashMessage(string id) => new(GmailClient.UntrashMessageCall(id));

    public static BatchCall GetAttachment(string messageId, string attachmentId) => new(GmailClient.AttachmentCall(messageId, attachmentId));
}

/// <summary>The successful answer of one batch part.</summary>
public sealed record BatchResponse(int Status, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    public T Decode<T>() => GmailJson.Deserialize<T>(Body, "batch");
}

/// <summary>The outcome of one batch part: a value or an error (the error is returned, not thrown).</summary>
public readonly record struct BatchResult<T>(T? Value, GmailException? Error)
{
    public bool IsSuccess => Error is null;

    /// <summary>The value, or throws the part's error.</summary>
    public T Get() => Error is null ? Value! : throw Error;

}

/// <summary>Builders of <see cref="BatchResult{T}"/>.</summary>
public static class BatchResult
{
    public static BatchResult<T> Success<T>(T value) => new(value, null);

    public static BatchResult<T> Failure<T>(GmailException error) => new(default, error);
}

internal sealed record ParsedPart(string ContentId, int Status, IReadOnlyDictionary<string, string> Headers, byte[] Body);

internal static class BatchCodec
{
    public const int MaxCalls = 50;
    private const string IdSuffix = "@gn.batch";

    public static string ContentId(int index) => FormattableString.Invariant($"item{index}{IdSuffix}");

    public static byte[] MakeBody(IReadOnlyList<Call> calls, string boundary)
    {
        var text = new StringBuilder();
        for (var index = 0; index < calls.Count; index++)
        {
            var call = calls[index];
            text.Append("--").Append(boundary).Append("\r\nContent-Type: application/http\r\nContent-ID: <").Append(ContentId(index)).Append(">\r\n\r\n");
            text.Append(call.Method).Append(' ').Append(call.PathAndQuery).Append("\r\n");
            if (call.Body is { } body)
            {
                text.Append("Content-Type: ").Append(call.ContentType).Append("\r\n\r\n");
                text.Append(Encoding.UTF8.GetString(body));
            }

            text.Append("\r\n");
        }

        text.Append("--").Append(boundary).Append("--\r\n");
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    public static string? Boundary(string? contentType)
    {
        if (contentType is null)
        {
            return null;
        }

        foreach (var piece in contentType.Split(';').Skip(1))
        {
            var pair = piece.Split('=', 2).Select(part => part.Trim()).ToArray();
            if (pair.Length == 2 && string.Equals(pair[0], "boundary", StringComparison.OrdinalIgnoreCase))
            {
                return pair[1].Trim('"');
            }
        }

        return null;
    }

    /// <summary>Splits a <c>multipart/mixed</c> answer into HTTP responses. The order is not guaranteed: callers match by Content-ID.</summary>
    public static List<ParsedPart> Parse(byte[] data, string boundary)
    {
        var text = Encoding.UTF8.GetString(data).Replace("\r\n", "\n", StringComparison.Ordinal);
        var delimiter = "--" + boundary;
        var parts = new List<ParsedPart>();
        foreach (var chunk in text.Split(delimiter).Skip(1))
        {
            if (chunk.StartsWith("--", StringComparison.Ordinal))
            {
                break;
            }

            var trimmed = chunk.TrimStart('\n');
            var split = trimmed.IndexOf("\n\n", StringComparison.Ordinal);
            if (split < 0)
            {
                continue;
            }

            var partHeaders = Headers(trimmed[..split]);
            var http = trimmed[(split + 2)..];
            if (!partHeaders.TryGetValue("content-id", out var id))
            {
                continue;
            }

            var bodySplit = http.IndexOf("\n\n", StringComparison.Ordinal);
            var head = bodySplit < 0 ? http : http[..bodySplit];
            var body = bodySplit < 0 ? string.Empty : http[(bodySplit + 2)..];
            var lines = head.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0)
            {
                throw GmailException.BatchFailure("empty part");
            }

            var statusLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (statusLine.Length < 2 || !int.TryParse(statusLine[1], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var status))
            {
                throw GmailException.BatchFailure("bad status line in batch response");
            }

            parts.Add(new ParsedPart(Normalize(id), status, Headers(string.Join('\n', lines.Skip(1))), Encoding.UTF8.GetBytes(body)));
        }

        return parts;
    }

    /// <summary><c>&lt;response-item3@gn.batch&gt;</c> answers <c>&lt;item3@gn.batch&gt;</c>.</summary>
    private static string Normalize(string id)
    {
        var value = id.Trim('<', '>', ' ', '\t');
        return value.StartsWith("response-", StringComparison.Ordinal) ? value["response-".Length..] : value;
    }

    private static Dictionary<string, string> Headers(string block)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in block.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
            {
                continue;
            }

            result[line[..colon].Trim().ToLowerInvariant()] = line[(colon + 1)..].Trim();
        }

        return result;
    }
}

public sealed partial class GmailClient
{
    /// <summary>
    /// Runs the calls as HTTP batches of up to 50 and returns one result per call, in order.
    /// Parts that fail for a retryable reason (429, 5xx) are retried with backoff; a 401 renews the token once.
    /// </summary>
    public async Task<IReadOnlyList<BatchResult<BatchResponse>>> BatchAsync(IReadOnlyList<BatchCall> calls, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calls);
        List<BatchResult<BatchResponse>> results = [];
        for (var start = 0; start < calls.Count; start += BatchCodec.MaxCalls)
        {
            var end = Math.Min(start + BatchCodec.MaxCalls, calls.Count);
            var chunk = calls.Skip(start).Take(end - start).Select(call => call.Call).ToList();
            results.AddRange(await RunBatchAsync(chunk, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }

    public async Task<IReadOnlyList<BatchResult<GmailMessage>>> BatchGetMessagesAsync(
        IReadOnlyList<string> ids,
        MessageFormat format = MessageFormat.Full,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var raw = await BatchAsync(ids.Select(id => BatchCall.GetMessage(id, format)).ToList(), cancellationToken).ConfigureAwait(false);
        return raw.Select(result =>
        {
            if (result.Error is { } error)
            {
                return BatchResult.Failure<GmailMessage>(error);
            }

            try
            {
                return BatchResult.Success(result.Value!.Decode<GmailMessage>());
            }
            catch (GmailException decoding)
            {
                return BatchResult.Failure<GmailMessage>(decoding);
            }
        }).ToList();
    }

    private async Task<BatchResult<BatchResponse>[]> RunBatchAsync(List<Call> calls, CancellationToken cancellationToken)
    {
        var outcomes = new BatchResult<BatchResponse>?[calls.Count];
        var pending = Enumerable.Range(0, calls.Count).ToList();
        var attemptNumber = 0;
        var renewed = false;
        while (pending.Count > 0)
        {
            Dictionary<string, ParsedPart> parts;
            try
            {
                parts = await PostBatchAsync(pending.Select(index => calls[index]).ToList(), cancellationToken).ConfigureAwait(false);
            }
            catch (GmailException error)
            {
                if (error.Failure == Failure.Permanent || _retry.Delay(attemptNumber, error) is not { } wait)
                {
                    throw;
                }

                await _clock.Sleep(wait, cancellationToken).ConfigureAwait(false);
                attemptNumber++;
                continue;
            }

            List<int> retryable = [];
            var hasUnauthorized = false;
            GmailException? worst = null;
            for (var position = 0; position < pending.Count; position++)
            {
                var index = pending[position];
                parts.TryGetValue(BatchCodec.ContentId(position), out var part);
                var outcome = Outcome(part, calls[index]);

                // The latest outcome is kept even for parts that will be retried: it is the answer if retries run out.
                outcomes[index] = outcome;
                if (outcome.Error is { } failure)
                {
                    if (failure.Status == 401 && !renewed)
                    {
                        hasUnauthorized = true;
                        retryable.Add(index);
                    }
                    else if (calls[index].Retry.Allows(failure))
                    {
                        retryable.Add(index);
                        worst ??= failure;
                    }
                }
            }

            if (hasUnauthorized)
            {
                renewed = true;
                _tokens.InvalidateAccessToken();
                pending = retryable;
                continue;
            }

            if (worst is null || retryable.Count == 0 || _retry.Delay(attemptNumber, worst) is not { } delay)
            {
                break;
            }

            await _clock.Sleep(delay, cancellationToken).ConfigureAwait(false);
            attemptNumber++;
            pending = retryable;
        }

        return outcomes.Select((outcome, index) => outcome ?? Outcome(null, calls[index])).ToArray();
    }

    /// <summary>Turns a parsed part into a result; a missing part is a batch error.</summary>
    private static BatchResult<BatchResponse> Outcome(ParsedPart? part, Call call)
    {
        if (part is null)
        {
            return BatchResult.Failure<BatchResponse>(GmailException.BatchFailure($"missing response for {call.Operation}"));
        }

        if (part.Status is >= 200 and < 300)
        {
            return BatchResult.Success(new BatchResponse(part.Status, part.Headers, part.Body));
        }

        part.Headers.TryGetValue("retry-after", out var retryAfter);
        return BatchResult.Failure<BatchResponse>(GmailException.Parse(call.Operation, part.Status, part.Body, retryAfter));
    }

    /// <summary>One <c>POST /batch/gmail/v1</c>; returns the parts keyed by the Content-ID of the request part.</summary>
    private async Task<Dictionary<string, ParsedPart>> PostBatchAsync(List<Call> calls, CancellationToken cancellationToken)
    {
        var boundary = "gnbatch_" + Guid.NewGuid().ToString("N");
        var call = new Call
        {
            Operation = "batch",
            Method = "POST",
            Path = "/batch/gmail/v1",
            Body = BatchCodec.MakeBody(calls, boundary),
            ContentType = $"multipart/mixed; boundary={boundary}",
            Cost = calls.Sum(item => item.Cost),
        };
        await _governor.AcquireAsync(call.Cost, cancellationToken).ConfigureAwait(false);
        using var first = await MakeRequestAsync(call, "multipart/mixed", cancellationToken).ConfigureAwait(false);
        var reply = await TransportAsync(first, "batch", cancellationToken).ConfigureAwait(false);
        if (reply.Status == 401)
        {
            _tokens.InvalidateAccessToken();
            await _governor.AcquireAsync(call.Cost, cancellationToken).ConfigureAwait(false);
            using var second = await MakeRequestAsync(call, "multipart/mixed", cancellationToken).ConfigureAwait(false);
            reply = await TransportAsync(second, "batch", cancellationToken).ConfigureAwait(false);
        }

        if (reply.Status is < 200 or >= 300)
        {
            throw FailFor("batch", reply);
        }

        var responseBoundary = BatchCodec.Boundary(reply.ContentType)
            ?? throw GmailException.BatchFailure("batch response without boundary");
        var result = new Dictionary<string, ParsedPart>(StringComparer.Ordinal);
        foreach (var part in BatchCodec.Parse(reply.Body, responseBoundary))
        {
            result.TryAdd(part.ContentId, part);
        }

        return result;
    }
}
