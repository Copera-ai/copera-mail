using System.Net;
using System.Net.Sockets;
using System.Text;

namespace GNative.Core.Auth;

/// <summary>What Google appended to the redirect URL.</summary>
public sealed record OAuthCallback(string? Code, string? State, string? Error);

/// <summary>One-shot HTTP server on <c>127.0.0.1:&lt;free port&gt;</c> that receives the OAuth redirect. It binds to the loopback address only.</summary>
public sealed class LoopbackServer : IDisposable
{
    private const int MaxRequestBytes = 16_384;
    private static readonly TimeSpan ReadDeadline = TimeSpan.FromSeconds(5);

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<OAuthCallback> _outcome = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private bool _finished;

    private LoopbackServer(TcpListener listener, int port)
    {
        _listener = listener;
        Port = port;
    }

    public int Port { get; }

    public string RedirectUri => $"http://127.0.0.1:{Port}/";

    /// <summary>Binds to a free loopback port and starts accepting.</summary>
    public static LoopbackServer Start()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start();
        }
        catch (SocketException error)
        {
            throw AuthException.Loopback("could not create the listener: " + error.SocketErrorCode);
        }

        var server = new LoopbackServer(listener, ((IPEndPoint)listener.LocalEndpoint).Port);
        _ = server.AcceptLoopAsync();
        return server;
    }

    /// <summary>
    /// Waits for the redirect. Cancelling the token (or <see cref="Stop"/>) closes the socket and ends the wait with
    /// <see cref="OperationCanceledException"/>; <see cref="Fail"/> ends it with that error.
    /// </summary>
    public async Task<OAuthCallback> WaitForCallbackAsync(CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(static state => ((LoopbackServer)state!).Fail(AuthException.Cancelled()), this);
        try
        {
            return await _outcome.Task.ConfigureAwait(false);
        }
        catch (AuthException error) when (error.Kind == AuthErrorKind.Cancelled)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    /// <summary>Ends the wait with this error (cancel, timeout) and closes the listener.</summary>
    public void Fail(AuthException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        Deliver(error, null);
    }

    public void Stop() => Deliver(AuthException.Cancelled(), null);

    public void Dispose()
    {
        Stop();
        _stop.Dispose();
    }

    private void Deliver(AuthException? error, OAuthCallback? callback)
    {
        lock (_gate)
        {
            if (_finished)
            {
                return;
            }

            _finished = true;
        }

        _listener.Stop();
        if (!_stop.IsCancellationRequested)
        {
            _stop.Cancel();
        }

        if (callback is not null)
        {
            _outcome.TrySetResult(callback);
        }
        else
        {
            _outcome.TrySetException(error!);
        }
    }

    // MARK: Connections

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                _ = HandleAsync(client);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // The listener was stopped: the loop is over.
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                limit.CancelAfter(ReadDeadline);
                var stream = client.GetStream();
                var buffer = new byte[MaxRequestBytes];
                var used = 0;

                // The request line is enough; keep reading until the header block ends or the buffer is full.
                while (used < buffer.Length)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(used), limit.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    used += read;
                    if (Encoding.UTF8.GetString(buffer, 0, used).Contains("\r\n\r\n", StringComparison.Ordinal))
                    {
                        break;
                    }
                }

                var parsed = ParseRequest(Encoding.UTF8.GetString(buffer, 0, used));
                var (status, page) = parsed switch
                {
                    { Callback.Error: not null } => ("400 Bad Request", Page("Sign-in cancelled", CloseTab)),
                    { Callback: not null } => ("200 OK", Page("Signed in", CloseTab)),
                    _ => ("404 Not Found", Page("Not found", string.Empty)),
                };
                var body = Encoding.UTF8.GetBytes(page);
                var head = $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\n"
                    + "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.UTF8.GetBytes(head), limit.Token).ConfigureAwait(false);
                await stream.WriteAsync(body, limit.Token).ConfigureAwait(false);
                await stream.FlushAsync(limit.Token).ConfigureAwait(false);
                if (parsed.Callback is { } callback)
                {
                    Deliver(null, callback);
                }
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // A dropped or stalled connection (a browser's speculative one) is ignored: the next one may carry the redirect.
            }
        }
    }

    private const string CloseTab = "You can close this tab and return to gnative.";

    /// <summary>The result of reading a request: a callback, or nothing (other path, favicon, bad method).</summary>
    internal sealed record ParsedRequest(OAuthCallback? Callback);

    /// <summary>Only <c>GET /?...</c> carrying <c>code</c> or <c>error</c> counts (a browser also asks for <c>/favicon.ico</c>).</summary>
    internal static ParsedRequest ParseRequest(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var line = text.Split("\r\n", 2)[0];
        var pieces = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (pieces.Length < 2 || pieces[0] != "GET" || !Uri.TryCreate("http://127.0.0.1" + pieces[1], UriKind.Absolute, out var url) || url.AbsolutePath != "/")
        {
            return new ParsedRequest(null);
        }

        var items = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            items.TryAdd(Unescape(parts[0]), parts.Length == 2 ? Unescape(parts[1]) : string.Empty);
        }

        var callback = new OAuthCallback(items.GetValueOrDefault("code"), items.GetValueOrDefault("state"), items.GetValueOrDefault("error"));
        return callback.Code is null && callback.Error is null ? new ParsedRequest(null) : new ParsedRequest(callback);

        static string Unescape(string value) => Uri.UnescapeDataString(value);
    }

    internal static string Page(string title, string message) =>
        $"<!doctype html><meta charset=\"utf-8\"><title>{title}</title>"
        + $"<body style=\"font-family:'Segoe UI',sans-serif;text-align:center;margin-top:20vh\"><h2>{title}</h2><p>{message}</p>";
}
