using GNative.Core.Mail;
using GNative.Core.Web;
using GNative.Desktop.Reader;

namespace GNative.Desktop.Tests.Reader;

internal sealed class FixtureProvider(ConversationContent content) : IConversationProvider
{
    public int Calls { get; private set; }

    public bool Fail { get; set; }

    public Task<ConversationContent> GetConversationAsync(ThreadKey key, CancellationToken cancellationToken)
    {
        Calls++;
        return Fail ? throw new InvalidOperationException("offline") : Task.FromResult(content with { Key = key });
    }
}

/// <summary>A provider that answers when the test says so, to look at the loading phase.</summary>
internal sealed class GatedProvider(ConversationContent content) : IConversationProvider
{
    private readonly TaskCompletionSource _gate = new();

    public void Release() => _gate.TrySetResult();

    public async Task<ConversationContent> GetConversationAsync(ThreadKey key, CancellationToken cancellationToken)
    {
        await _gate.Task;
        return content with { Key = key };
    }
}

internal static class ReaderFixtures
{
    public static readonly AccountId Atelier = new("atelier");
    public static readonly ThreadKey Key = new(Atelier, "t1");
    public static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_766_000_000);

    public static ConversationParticipant Tomas => new("Tomás Reis", "tomas@nodo.example");

    public static ConversationParticipant Lia => new("Lia Duarte", "lia@atelier.example", IsMe: true);

    public static ConversationMessage Message(string id, ConversationParticipant? from = null, int hoursAgo = 0, string? html = null, string text = "Hello") =>
        new()
        {
            Id = id,
            Sender = from ?? Tomas,
            Date = Now.AddHours(-hoursAgo),
            To = [Lia],
            Html = html,
            PlainText = text,
        };

    public static ConversationContent Content(params ConversationMessage[] messages) => new()
    {
        Key = Key,
        Subject = "Q1 roadmap",
        AccountName = "Atelier",
        Messages = messages,
        MeName = "Lia Duarte",
        MeEmail = "lia@atelier.example",
    };

    public static ConversationViewModel Loaded(ConversationContent content, FixtureProvider? provider = null)
    {
        var model = new ConversationViewModel(provider ?? new FixtureProvider(content), TimeZoneInfo.Utc, new FixedClock());
        model.LoadAsync(Key).GetAwaiter().GetResult();
        return model;
    }
}

internal sealed class FixedClock : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => ReaderFixtures.Now;
}
