using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Tests.Store;

/// <summary>Two fictitious test accounts on a throwaway in-memory store.</summary>
internal sealed class Fixture : IDisposable
{
    public Fixture()
    {
        Store = MailStore.InMemory();
        Store.SaveAccountAsync(AccountA).GetAwaiter().GetResult();
        Store.SaveAccountAsync(AccountB).GetAwaiter().GetResult();
    }

    public MailStore Store { get; }

    public Account AccountA { get; } = new(new AccountId("account-a"), "alice@example.test", "Alice Test", 0);

    public Account AccountB { get; } = new(new AccountId("account-b"), "bob@example.test", "Bob Test", 1);

    /// <summary>Deterministic dates: <c>Day(n)</c> is n days after the epoch.</summary>
    public static DateTimeOffset Day(double number) => DateTimeOffset.UnixEpoch.AddSeconds(number * 86_400);

    public static string[] Inbox { get; } = [SystemLabel.Inbox];

    public Message Message(
        string id,
        string thread,
        double day,
        AccountId? account = null,
        string[]? labels = null,
        string subject = "Subject",
        string snippet = "snippet",
        string from = "carol@example.test",
        ValueList<Attachment>? attachments = null) =>
        new(
            id,
            account ?? AccountA.Id,
            thread,
            Day(day),
            snippet: snippet,
            subject: subject,
            from: new EmailAddress(from, "Carol Test"),
            to: [new EmailAddress("alice@example.test")],
            labelIds: (labels ?? Inbox).ToValueList(),
            attachments: attachments);

    /// <summary>One thread with a single message.</summary>
    public Task PutAsync(string id, double day, AccountId? account = null, string[]? labels = null, string subject = "Subject")
    {
        var owner = account ?? AccountA.Id;
        return Store.UpsertThreadAsync(
            owner, $"t-{id}", [Message(id, $"t-{id}", day, owner, labels, subject)]);
    }

    public void Dispose() => Store.Dispose();

    public static async Task AssertStoreErrorAsync(StoreErrorKind kind, string detail, Func<Task> action)
    {
        var error = await Assert.ThrowsAsync<StoreException>(action);
        Assert.Equal(kind, error.Kind);
        Assert.Equal(detail, error.Detail);
    }
}

/// <summary>Records every value a stream emits, so tests can assert exactly what was (and was not) emitted.</summary>
internal sealed class Emissions<T> : IAsyncDisposable
{
    private readonly List<T> _values = [];
    private readonly CancellationTokenSource _cancel = new();
    private readonly Task _task;

    public Emissions(Func<CancellationToken, IAsyncEnumerable<T>> stream)
    {
        _task = Task.Run(async () =>
        {
            try
            {
                await foreach (var value in stream(_cancel.Token))
                {
                    lock (_values)
                    {
                        _values.Add(value);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Stopped by the test.
            }
        });
    }

    public IReadOnlyList<T> Values
    {
        get
        {
            lock (_values)
            {
                return [.. _values];
            }
        }
    }

    /// <summary>Waits (up to the timeout) until at least <paramref name="count"/> values arrived.</summary>
    public async Task<bool> WaitForAsync(int count, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (Values.Count < count)
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(10);
        }

        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await _cancel.CancelAsync();
        await _task;
        _cancel.Dispose();
    }
}
