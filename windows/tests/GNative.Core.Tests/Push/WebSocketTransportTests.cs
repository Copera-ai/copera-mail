using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using GNative.Core.Push;

namespace GNative.Core.Tests.Push;

/// <summary>The production transport against a loopback relay (127.0.0.1 only; no real network).</summary>
public sealed class WebSocketTransportTests
{
    private static string FreePrefix()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return $"http://127.0.0.1:{port}/";
    }

    private static CancellationToken Ct => new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token;

    private static Uri WsUrl(string prefix) => new(prefix.Replace("http://", "ws://", StringComparison.Ordinal) + "v1/push?account=a&device=d");

    [Fact]
    public async Task ARefusedHandshakeSurfacesTheStatusAndRetryAfter()
    {
        var prefix = FreePrefix();
        using var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();
        var server = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            context.Response.StatusCode = 429;
            context.Response.AddHeader("Retry-After", "17");
            context.Response.Close();
        });

        var error = await Assert.ThrowsAsync<PushTransportException>(() =>
            new ClientWebSocketTransport().ConnectAsync(WsUrl(prefix), "token", Ct));
        await server;
        var rejected = Assert.IsType<PushTransportFailure.Rejected>(error.Failure);
        Assert.Equal(429, rejected.Status);
        Assert.Equal(TimeSpan.FromSeconds(17), rejected.RetryAfter);
    }

    [Fact]
    public async Task NothingListeningIsANetworkFailure()
    {
        var error = await Assert.ThrowsAsync<PushTransportException>(() =>
            new ClientWebSocketTransport { ConnectTimeout = TimeSpan.FromSeconds(5) }
                .ConnectAsync(WsUrl(FreePrefix()), "token", Ct));
        Assert.IsType<PushTransportFailure.Network>(error.Failure);
    }

    [Fact]
    public async Task ReceivesTextFramesSendsTextAndSeesTheCloseCode()
    {
        var prefix = FreePrefix();
        using var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();
        string? bearerSeen = null;
        string? echoed = null;
        var server = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            bearerSeen = context.Request.Headers["Authorization"];
            var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
            await socket.SendAsync(Encoding.UTF8.GetBytes(Frames.Ready), WebSocketMessageType.Text, true, CancellationToken.None);
            // A binary message must be skipped by the client.
            await socket.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, true, CancellationToken.None);
            var buffer = new byte[256];
            var received = await socket.ReceiveAsync(buffer, CancellationToken.None);
            echoed = Encoding.UTF8.GetString(buffer, 0, received.Count);
            await socket.SendAsync(Encoding.UTF8.GetBytes(Frames.TestOk), WebSocketMessageType.Text, true, CancellationToken.None);
            await socket.CloseOutputAsync((WebSocketCloseStatus)4001, null, CancellationToken.None);
        });

        await using var connection = await new ClientWebSocketTransport().ConnectAsync(WsUrl(prefix), "secret-token", Ct);
        Assert.Equal(Frames.Ready, await connection.ReceiveAsync(Ct));
        await connection.SendAsync(PushCodec.TestFrame, Ct);
        Assert.Equal(Frames.TestOk, await connection.ReceiveAsync(Ct));
        var closed = await Assert.ThrowsAsync<PushTransportException>(() => connection.ReceiveAsync(Ct));
        await server;
        Assert.Equal(new PushTransportFailure.Closed(4001), closed.Failure);
        Assert.Equal("Bearer secret-token", bearerSeen);
        Assert.Equal(PushCodec.TestFrame, echoed);
    }

    [Fact]
    public async Task ALocalCloseEndsAPendingReceiveWithTheLocalCode()
    {
        var prefix = FreePrefix();
        using var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();
        var server = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
            await socket.SendAsync(Encoding.UTF8.GetBytes(Frames.Ready), WebSocketMessageType.Text, true, CancellationToken.None);
            var buffer = new byte[16];
            try
            {
                await socket.ReceiveAsync(buffer, CancellationToken.None);
            }
            catch (WebSocketException)
            {
                // The client aborts after its close frame.
            }
        });

        await using var connection = await new ClientWebSocketTransport().ConnectAsync(WsUrl(prefix), "t", Ct);
        Assert.Equal(Frames.Ready, await connection.ReceiveAsync(Ct));
        var pending = connection.ReceiveAsync(Ct);
        await connection.CloseAsync(1000);
        var closed = await Assert.ThrowsAsync<PushTransportException>(() => pending);
        await server.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(new PushTransportFailure.Closed(1000), closed.Failure);
    }
}
