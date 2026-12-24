using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Desktop.Composer;

namespace GNative.Desktop.Tests.Composer;

internal static class ComposerFixtures
{
    public static readonly AccountId Personal = new("personal");
    public static readonly AccountId Atelier = new("atelier");
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.Utc;
    public static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_766_000_000);

    public static readonly IReadOnlyList<ComposerSender> Senders =
    [
        new(Personal, "Personal", "Lia Duarte", "lia.duarte@gmail.example"),
        new(Atelier, "Atelier", "Lia Duarte", "lia@atelier.example"),
        new(Atelier, "Atelier", "Atelier Studio", "studio@atelier.example", IsAlias: true),
    ];

    public static readonly IReadOnlyDictionary<AccountId, IReadOnlyList<ComposerSignature>> Signatures =
        new Dictionary<AccountId, IReadOnlyList<ComposerSignature>>
        {
            [Personal] = [new ComposerSignature("p1", "Personal", "<div>Lia</div>")],
            [Atelier] = [new ComposerSignature("a1", "Studio", "<div>Lia Duarte, Atelier</div>"), new ComposerSignature("a2", "Short", "<div>L.</div>")],
        };

    public static ReplySource Source(string from = "tomas@nodo.example", string[]? to = null, string[]? cc = null) =>
        new(new ThreadKey(Atelier, "t1"), "m1", new EmailAddress(from, "Tomás Reis"), "Q1 roadmap", Now)
        {
            To = [.. (to ?? ["lia@atelier.example"]).Select(address => new EmailAddress(address))],
            Cc = [.. (cc ?? []).Select(address => new EmailAddress(address))],
            PlainText = "Can you send the deck?",
        };

    public static ComposerModel Make(ComposerMode mode = ComposerMode.New, ReplySource? source = null, IReadOnlyList<EmailAddress>? to = null) =>
        new(
            Senders,
            mode,
            source,
            signatures: Signatures,
            defaultSignatures: new Dictionary<AccountId, string> { [Atelier] = "a1" },
            initialTo: to,
            zone: Zone,
            clock: () => Now);
}
