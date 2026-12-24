namespace GNative.Core.Gmail;

public sealed record RetryPolicy
{
    /// <summary>Repeats after the first attempt (0 turns retries off).</summary>
    public int MaxRetries { get; init; } = 5;

    public double MinDelay { get; init; } = 1;

    public double MaxDelay { get; init; } = 32;

    public double Factor { get; init; } = 2;

    /// <summary>Adds a random 0...delay on top, so clients do not retry together.</summary>
    public bool Jitter { get; init; } = true;

    /// <summary>Largest <c>Retry-After</c> the client agrees to wait; a bigger one returns the error right away.</summary>
    public double MaxRetryAfter { get; init; } = 120;

    /// <summary>Random source in 0...1 for the jitter (tests make it deterministic).</summary>
    public Func<double> Random { get; init; } = static () => System.Random.Shared.NextDouble();

    /// <summary>Production: up to 5 retries after 1, 2, 4, 8 and 16 s plus jitter.</summary>
    public static RetryPolicy Standard { get; } = new();

    public static RetryPolicy None { get; } = new() { MaxRetries = 0 };

    /// <summary>How long to wait before retry number <paramref name="attempt"/> (0-based), or null to give up.</summary>
    public double? Delay(int attempt, GmailException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (attempt >= MaxRetries)
        {
            return null;
        }

        var delay = Math.Min(MinDelay * Math.Pow(Factor, attempt), Math.Max(MaxDelay, MinDelay));
        if (Jitter)
        {
            delay += delay * Random();
        }

        if (error.RetryAfter is { } wanted)
        {
            if (wanted > MaxRetryAfter)
            {
                return null;
            }

            delay = Math.Max(delay, wanted);
        }

        return delay;
    }
}

internal static class Retrying
{
    public static async Task<T> RunAsync<T>(
        RetryPolicy policy,
        RetryClass retryClass,
        GmailClock clock,
        Func<Task<T>> attempt,
        CancellationToken cancellationToken)
    {
        var attemptNumber = 0;
        while (true)
        {
            try
            {
                return await attempt().ConfigureAwait(false);
            }
            catch (GmailException error)
            {
                if (!retryClass.Allows(error) || policy.Delay(attemptNumber, error) is not { } delay)
                {
                    throw;
                }

                await clock.Sleep(delay, cancellationToken).ConfigureAwait(false);
                attemptNumber++;
            }
        }
    }
}
