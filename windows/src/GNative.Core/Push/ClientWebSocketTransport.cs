using System.Globalization;
using System.Net.WebSockets;
using System.Text;

namespace GNative.Core.Push;

/// <summary>The production transport, on <see cref="ClientWebSocket"/> (no Windows APIs).</summary>
public sealed class ClientWebSocketTransport : IPushTransport
{
    /// <summary>Deadline for the TCP, TLS and upgrade handshake together.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public async Task<IPushConnection> ConnectAsync(Uri url, string bearer, CancellationToken cancellationToken)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + bearer);
        // The relay sends no pings: liveness is checked with test frames, so no protocol-level keepalive here.
        socket.Options.KeepAliveInterval = TimeSpan.Zero;
        socket.Options.CollectHttpResponseDetails = true;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ConnectTimeout);
        try
        {
            await socket.ConnectAsync(url, deadline.Token).ConfigureAwait(false);
            return new Connection(socket);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            socket.Dispose();
            throw new PushTransportException(new PushTransportFailure.Network("connect timed out"));
        }
        catch (Exception error) when (error is WebSocketException or HttpRequestException or IOException)
        {
            var failure = Translate(socket, error);
            socket.Dispose();
            throw new PushTransportException(failure);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static PushTransportFailure Translate(ClientWebSocket socket, Exception error)
    {
        var status = (int)socket.HttpStatusCode;
        if (status is not 0 and not 101)
        {
            return new PushTransportFailure.Rejected(status, RetryAfter(socket));
        }

        return new PushTransportFailure.Network(error.Message);
    }

    private static TimeSpan? RetryAfter(ClientWebSocket socket)
    {
        var headers = socket.HttpResponseHeaders;
        if (headers is null)
        {
            return null;
        }

        foreach (var (name, values) in headers)
        {
            if (!name.Equals("Retry-After", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = values.FirstOrDefault()?.Trim();
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && double.IsFinite(seconds))
            {
                return TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 86_400));
            }
        }

        return null;
    }

    private sealed class Connection(ClientWebSocket socket) : IPushConnection
    {
        /// <summary>The relay's frames are tiny (the protocol caps client frames at 4 KiB); a message this large is a broken peer.</summary>
        private const int MaxMessageBytes = 1 << 20;

        private static readonly TimeSpan CloseDeadline = TimeSpan.FromSeconds(2);

        private int _localCode = -1;

        public async Task<string> ReceiveAsync(CancellationToken cancellationToken)
        {
            var buffer = new byte[4096];
            using var message = new MemoryStream();
            var text = true;
            while (true)
            {
                ValueWebSocketReceiveResult result;
                try
                {
                    result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is WebSocketException or ObjectDisposedException or IOException
                    or InvalidOperationException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    // An abort (our own close) surfaces as an OperationCanceledException that is not the caller's cancel.
                    throw new PushTransportException(Failure(error));
                }

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    throw new PushTransportException(new PushTransportFailure.Closed(CloseCode()));
                }

                // The v1 protocol is text only: binary messages are read and dropped.
                text &= result.MessageType == WebSocketMessageType.Text;
                if (message.Length + result.Count > MaxMessageBytes)
                {
                    throw new PushTransportException(new PushTransportFailure.Network("message too large"));
                }

                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                {
                    continue;
                }

                if (text)
                {
                    return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                }

                message.SetLength(0);
                text = true;
            }
        }

        public async Task SendAsync(string text, CancellationToken cancellationToken)
        {
            try
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is WebSocketException or ObjectDisposedException or IOException
                or InvalidOperationException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                throw new PushTransportException(Failure(error));
            }
        }

        public async Task CloseAsync(int code)
        {
            if (Interlocked.CompareExchange(ref _localCode, code, -1) != -1)
            {
                return;
            }

            try
            {
                using var deadline = new CancellationTokenSource(CloseDeadline);
                await socket.CloseOutputAsync((WebSocketCloseStatus)code, null, deadline.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is WebSocketException or ObjectDisposedException or IOException
                or InvalidOperationException or OperationCanceledException or ArgumentException)
            {
                // The socket is already gone or the peer did not answer in time: abort below ends it either way.
            }

            // Unblocks a pending receive; the peer has already seen the close frame.
            socket.Abort();
        }

        public ValueTask DisposeAsync()
        {
            socket.Dispose();
            return ValueTask.CompletedTask;
        }

        private int? CloseCode()
        {
            var local = Volatile.Read(ref _localCode);
            if (local != -1)
            {
                return local;
            }

            return socket.CloseStatus is { } status ? (int)status : null;
        }

        private PushTransportFailure Failure(Exception error)
        {
            var local = Volatile.Read(ref _localCode);
            if (local != -1)
            {
                return new PushTransportFailure.Closed(local);
            }

            if (error is WebSocketException { WebSocketErrorCode: WebSocketError.ConnectionClosedPrematurely })
            {
                return new PushTransportFailure.Closed(1006);
            }

            return socket.CloseStatus is { } status
                ? new PushTransportFailure.Closed((int)status)
                : new PushTransportFailure.Network(error.Message);
        }
    }
}
