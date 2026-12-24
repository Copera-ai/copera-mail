using System.Runtime.CompilerServices;
using GNative.Core.AI;

namespace GNative.Core.Tests.AI;

// The deadline and cancellation shell that every streamed call (HTTP or CLI) runs inside.
public sealed class StreamGuardTests
{
    private static async IAsyncEnumerable<AIChunk> Produce(int count, TimeSpan gap, bool thenSilence, [EnumeratorCancellation] CancellationToken token)
    {
        for (var index = 0; index < count; index++)
        {
            await Task.Delay(gap, token);
            yield return AIChunk.Text("x");
        }

        if (thenSilence)
        {
            await Task.Delay(Timeout.Infinite, token);
        }
    }

    private static async IAsyncEnumerable<AIChunk> Throwing(Exception error)
    {
        await Task.Yield();
        if (error is not null)
        {
            throw error;
        }

        yield break;
    }

    private static async Task<List<AIChunk>> Drain(IAsyncEnumerable<AIChunk> stream, TimeSpan? consumerDelay = null)
    {
        var chunks = new List<AIChunk>();
        await foreach (var chunk in stream)
        {
            chunks.Add(chunk);
            if (consumerDelay is { } delay)
            {
                await Task.Delay(delay);
            }
        }

        return chunks;
    }

    [Fact]
    public async Task SilenceBeyondTheIdleDeadlineIsATimeout()
    {
        var stream = StreamGuard.Run(TimeSpan.FromMilliseconds(250), null, (_, token) => Produce(2, TimeSpan.FromMilliseconds(10), true, token));
        var error = await Assert.ThrowsAsync<AIException>(() => Drain(stream));
        Assert.Equal(AIError.Timeout, error.Error);
    }

    [Fact]
    public async Task ASlowConsumerIsNotTheProvidersSilence()
    {
        // The consumer needs longer per chunk than the idle deadline; the provider is quick, so there must be no timeout.
        var stream = StreamGuard.Run(TimeSpan.FromMilliseconds(250), null, (_, token) => Produce(3, TimeSpan.FromMilliseconds(5), false, token));
        Assert.Equal(3, (await Drain(stream, TimeSpan.FromMilliseconds(400))).Count);
    }

    [Fact]
    public async Task TheTotalDeadlineEndsAChattyStream()
    {
        var stream = StreamGuard.Run(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(400), (_, token) => Produce(1000, TimeSpan.FromMilliseconds(20), false, token));
        Assert.Equal(AIError.Timeout, (await Assert.ThrowsAsync<AIException>(() => Drain(stream))).Error);
    }

    [Fact]
    public async Task CancellationByTheCallerStaysACancellation()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var stream = StreamGuard.Run(TimeSpan.FromSeconds(30), null, (_, token) => Produce(1, TimeSpan.FromMilliseconds(5), true, token), cts.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Drain(stream));
    }

    [Fact]
    public async Task AnyOtherFailureIsANetworkError()
    {
        var stream = StreamGuard.Run(TimeSpan.FromSeconds(30), null, (_, _) => Throwing(new IOException("the URL and other details must not leak")));
        var error = (await Assert.ThrowsAsync<AIException>(() => Drain(stream))).Error;
        Assert.Equal(AIError.Network, error);
        Assert.DoesNotContain("URL", error.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAIErrorPassesThroughUntouched()
    {
        var stream = StreamGuard.Run(TimeSpan.FromSeconds(30), null, (_, _) => Throwing(new AIException(AIError.Unauthorized)));
        Assert.Equal(AIError.Unauthorized, (await Assert.ThrowsAsync<AIException>(() => Drain(stream))).Error);
    }

    [Fact]
    public async Task NothingHappensUntilTheStreamIsIterated()
    {
        var started = false;
        async IAsyncEnumerable<AIChunk> Work()
        {
            started = true;
            await Task.Yield();
            yield return AIChunk.Done;
        }

        var stream = StreamGuard.Run(TimeSpan.FromSeconds(30), null, (_, _) => Work());
        await Task.Delay(50);
        Assert.False(started);
        Assert.Single(await Drain(stream));
        Assert.True(started);
    }
}
