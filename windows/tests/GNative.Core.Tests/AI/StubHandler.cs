using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace GNative.Core.Tests.AI;

/// <summary>What a fake route does with a request.</summary>
internal abstract record StubBehavior
{
    private StubBehavior()
    {
    }

    /// <summary>Answers at once with a status, headers and a body, then finishes.</summary>
    public static StubBehavior Reply(int status, string body = "", Dictionary<string, string>? headers = null) => new ReplyBehavior(status, body, headers ?? []);

    /// <summary>Answers with a server-sent-events body.</summary>
    public static StubBehavior Sse(string body, int status = 200) =>
        new ReplyBehavior(status, body, new Dictionary<string, string> { ["Content-Type"] = "text/event-stream" });

    /// <summary>A JSON body.</summary>
    public static StubBehavior JsonReply(string body, int status = 200) =>
        new ReplyBehavior(status, body, new Dictionary<string, string> { ["Content-Type"] = "application/json" });

    /// <summary>Answers with a status and the chunks, then stays open until the client cancels (to watch the cancellation).</summary>
    public static StubBehavior ChunksThenHang(params string[] chunks) => new HangBehavior(200, chunks);

    /// <summary>Fails the request like a network error.</summary>
    public static StubBehavior Failure { get; } = new FailureBehavior();

    /// <summary>Never answers.</summary>
    public static StubBehavior Silent { get; } = new SilentBehavior();

    internal sealed record ReplyBehavior(int Status, string Body, Dictionary<string, string> Headers) : StubBehavior;

    internal sealed record HangBehavior(int Status, string[] Chunks) : StubBehavior;

    internal sealed record FailureBehavior : StubBehavior;

    internal sealed record SilentBehavior : StubBehavior;
}

/// <summary>A request as the fake server saw it.</summary>
internal sealed record RecordedRequest(Uri Url, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    public string? Header(string name) => Headers.FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    public JsonObject? Json
    {
        get
        {
            try
            {
                return JsonNode.Parse(Body) as JsonObject;
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }
    }
}

/// <summary>A fake network for <see cref="HttpClient"/>: no sockets, one instance per test, so tests share no routes or records.</summary>
internal sealed class StubHandler : HttpMessageHandler
{
    private readonly Func<RecordedRequest, StubBehavior> _route;
    private readonly List<RecordedRequest> _requests = [];
    private readonly Lock _gate = new();
    private int _stopped;

    public StubHandler(Func<RecordedRequest, StubBehavior> route)
    {
        _route = route;
        Client = new HttpClient(this, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public HttpClient Client { get; }

    public IReadOnlyList<RecordedRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>How many streaming answers were closed by the client.</summary>
    public int StoppedCount => Volatile.Read(ref _stopped);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Client.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers)
        {
            headers[header.Key] = string.Join(",", header.Value);
        }

        byte[] body = [];
        if (request.Content is { } content)
        {
            foreach (var header in content.Headers)
            {
                headers[header.Key] = string.Join(",", header.Value);
            }

            body = await content.ReadAsByteArrayAsync(cancellationToken);
        }

        var recorded = new RecordedRequest(request.RequestUri!, headers, body);
        lock (_gate)
        {
            _requests.Add(recorded);
        }

        switch (_route(recorded))
        {
            case StubBehavior.ReplyBehavior reply:
                return Respond(reply.Status, reply.Headers, new StringContent(reply.Body, Encoding.UTF8));
            case StubBehavior.HangBehavior hang:
                return Respond(hang.Status, [], new StreamContent(new HangingStream(hang.Chunks, () => Interlocked.Increment(ref _stopped))));
            case StubBehavior.FailureBehavior:
                throw new HttpRequestException("connection refused (stub)");
            default:
                await Task.Delay(Timeout.Infinite, cancellationToken);
                throw new InvalidOperationException("unreachable");
        }
    }

    private static HttpResponseMessage Respond(int status, Dictionary<string, string> headers, HttpContent content)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = content };
        foreach (var (name, value) in headers)
        {
            if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                content.Headers.ContentType = MediaTypeHeaderValue.Parse(value);
            }
            else
            {
                response.Headers.TryAddWithoutValidation(name, value);
            }
        }

        return response;
    }

    /// <summary>Delivers the chunks, then blocks until the reader cancels; counts the disposal (the connection closing).</summary>
    private sealed class HangingStream : Stream
    {
        private readonly Queue<byte[]> _chunks;
        private readonly Action _onClose;
        private bool _closed;

        public HangingStream(string[] chunks, Action onClose)
        {
            _chunks = new Queue<byte[]>(chunks.Select(Encoding.UTF8.GetBytes));
            _onClose = onClose;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_chunks.TryDequeue(out var chunk))
            {
                chunk.CopyTo(buffer);
                return chunk.Length;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_closed)
            {
                _closed = true;
                _onClose();
            }

            base.Dispose(disposing);
        }
    }
}
