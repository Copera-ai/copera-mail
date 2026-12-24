using System.Net;
using System.Text;
using GNative.Core.Avatar;

namespace GNative.Core.Tests.Avatar;

/// <summary>A scratch folder that goes away with the test.</summary>
internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gn-avatar-" + Guid.NewGuid().ToString("N"));
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // The test never wrote anything.
        }
    }
}

/// <summary>What a stub route answers. A null status means "never answer" (to exercise the timeout).</summary>
internal sealed record StubReply(int? Status, byte[]? Body = null, IReadOnlyDictionary<string, string>? Headers = null, bool Streamed = false);

/// <summary>A fake network for <see cref="HttpClient"/>: routes by URL, no sockets.</summary>
internal sealed class StubHandler(Func<Uri, StubReply> route) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var reply = route(request.RequestUri!);
        if (reply.Status is not { } status)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }

        var response = new HttpResponseMessage((HttpStatusCode)status) { RequestMessage = request };
        var body = reply.Body ?? [];
        // A streamed body has no Content-Length, like a chunked response.
        response.Content = reply.Streamed ? new StreamContent(new NonSeekableStream(body)) : new ByteArrayContent(body);
        foreach (var (name, value) in reply.Headers ?? new Dictionary<string, string>())
        {
            if (name == "Location")
            {
                response.Headers.Location = new Uri(value, UriKind.RelativeOrAbsolute);
            }
            else
            {
                response.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }

        return response;
    }
}

/// <summary>A read-only stream that does not report a length.</summary>
internal sealed class NonSeekableStream(byte[] data) : Stream
{
    private int _position;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var take = Math.Min(count, data.Length - _position);
        Array.Copy(data, _position, buffer, offset, take);
        _position += take;
        return take;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>DNS and HTTP in one fake (no real network), with logs of what was asked.</summary>
internal sealed class FakeNet : IAvatarFetching, IDnsResolving
{
    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]> _http = [];
    private readonly Dictionary<string, string[]> _txt = [];
    private readonly List<string> _httpLog = [];
    private readonly List<string> _dnsLog = [];

    public void Http(string url, byte[] body)
    {
        lock (_gate)
        {
            _http[url] = body;
        }
    }

    public void Http(string url, string body) => Http(url, Encoding.UTF8.GetBytes(body));

    public void Txt(string name, string value)
    {
        lock (_gate)
        {
            _txt[name] = [value];
        }
    }

    public void ClearHttp()
    {
        lock (_gate)
        {
            _http.Clear();
        }
    }

    public void ClearLogs()
    {
        lock (_gate)
        {
            _httpLog.Clear();
            _dnsLog.Clear();
        }
    }

    public IReadOnlyList<string> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _httpLog];
            }
        }
    }

    public IReadOnlyList<string> Lookups
    {
        get
        {
            lock (_gate)
            {
                return [.. _dnsLog];
            }
        }
    }

    public bool Silent
    {
        get
        {
            lock (_gate)
            {
                return _httpLog.Count == 0 && _dnsLog.Count == 0;
            }
        }
    }

    public Task<Fetched> GetAsync(Uri url, int maxBytes, FetchScope scope, CancellationToken cancellationToken = default)
    {
        byte[]? body;
        lock (_gate)
        {
            _httpLog.Add(url.AbsoluteUri);
            _http.TryGetValue(url.AbsoluteUri, out body);
        }

        if (body is null)
        {
            throw new FetchException(FetchError.Status);
        }

        if (body.Length > maxBytes)
        {
            throw new FetchException(FetchError.TooLarge);
        }

        return Task.FromResult(new Fetched(body, null, url));
    }

    public Task<IReadOnlyList<string>> TxtAsync(string name, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _dnsLog.Add(name);
            return Task.FromResult<IReadOnlyList<string>>(_txt.TryGetValue(name, out var value) ? value : []);
        }
    }
}

internal static class DnsTestSupport
{
    /// <summary>Builds an answer to <paramref name="query"/> (id and question repeated) with the given TXT records.</summary>
    internal static byte[] Answer(byte[] query, string[] txts, bool truncated = false, byte rcode = 0)
    {
        var output = new List<byte>(query[..2]);
        output.AddRange([(byte)(0x81 | (truncated ? 2 : 0)), (byte)(0x80 | rcode), 0, 1, 0, (byte)txts.Length, 0, 0, 0, 0]);
        output.AddRange(query[12..]);
        foreach (var text in txts)
        {
            output.AddRange([0xC0, 0x0C, 0, 16, 0, 1, 0, 0, 0, 60]);
            var data = Encoding.UTF8.GetBytes(text);
            var rdata = new List<byte> { (byte)data.Length };
            rdata.AddRange(data);
            output.AddRange([(byte)(rdata.Count >> 8), (byte)(rdata.Count & 0xFF)]);
            output.AddRange(rdata);
        }

        return [.. output];
    }
}
