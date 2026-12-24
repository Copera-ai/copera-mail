using GNative.Core.Model;

namespace GNative.Desktop.Composer;

public enum AiAvailability
{
    Ready,

    /// <summary>No provider chosen yet: the button opens Settings, AI.</summary>
    NotConfigured,
}

public sealed record AiDraftRequest(string Prompt)
{
    public string Subject { get; init; } = string.Empty;

    public IReadOnlyList<EmailAddress> Recipients { get; init; } = [];

    /// <summary>The message being answered, as plain text, when there is one (replies only).</summary>
    public string? ReplyContext { get; init; }

    public string SenderName { get; init; } = string.Empty;
}

/// <summary>A quick change offered after a draft is inserted (the "Polish" chip and the more menu).</summary>
public enum AiRefineAction
{
    Polish,
    Shorter,
    Longer,
    MoreFormal,
    MoreCasual,
    FixGrammar,
}

public static class AiRefineActions
{
    /// <summary>The actions of the more menu (Polish has its own chip).</summary>
    public static IReadOnlyList<AiRefineAction> Menu { get; } =
        [AiRefineAction.Shorter, AiRefineAction.Longer, AiRefineAction.MoreFormal, AiRefineAction.MoreCasual, AiRefineAction.FixGrammar];

    public static string Title(this AiRefineAction action) => action switch
    {
        AiRefineAction.Polish => "Polish",
        AiRefineAction.Shorter => "Shorter",
        AiRefineAction.Longer => "Longer",
        AiRefineAction.MoreFormal => "More formal",
        AiRefineAction.MoreCasual => "More casual",
        _ => "Fix grammar",
    };

    /// <summary>What the model is asked to do.</summary>
    public static string Instruction(this AiRefineAction action) => action switch
    {
        AiRefineAction.Polish => "Polish the draft: improve clarity, flow and tone, and keep it about the same length.",
        AiRefineAction.Shorter => "Make the draft shorter and more direct. Keep every important point.",
        AiRefineAction.Longer => "Make the draft longer and a little more detailed. Do not invent facts.",
        AiRefineAction.MoreFormal => "Make the draft more formal and professional.",
        AiRefineAction.MoreCasual => "Make the draft more casual and friendly.",
        _ => "Fix grammar, spelling and punctuation only. Keep the wording otherwise.",
    };
}

/// <summary>"Describe your change": rewrite the text already in the body.</summary>
public sealed record AiRefineRequest(string Text, string Instruction)
{
    public string? ReplyContext { get; init; }

    public string SenderName { get; init; } = string.Empty;
}

/// <summary>How an AI stream ends badly. Nothing here carries e-mail text or provider output.</summary>
public sealed class AiComposeException : Exception
{
    public AiComposeException(bool notConfigured)
        : base(notConfigured ? "No AI provider is set up." : "The AI request failed.")
    {
        NotConfigured = notConfigured;
    }

    public AiComposeException()
        : this(false)
    {
    }

    public AiComposeException(string message)
        : base(message)
    {
    }

    public AiComposeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>No provider is set up (or it went away): the composer shows "Set up AI...".</summary>
    public bool NotConfigured { get; }
}

/// <summary>The account that fits a prompt and who it is for ("From Nodo picked for Tomás").</summary>
public sealed record AiSenderPick(ComposerSender Sender, string? RecipientName);

/// <summary>What "Draft with AI" and the AI Home need (the engine's AI client implements it; the app has a fake that streams).</summary>
public interface IAiComposeService
{
    Task<AiAvailability> AvailabilityAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams the draft text in pieces; cancelling stops it. An empty prompt with a reply context means "write a suitable reply".
    /// Throws <see cref="AiComposeException"/>.
    /// </summary>
    IAsyncEnumerable<string> DraftAsync(AiDraftRequest request, CancellationToken cancellationToken = default);

    /// <summary>Streams the rewritten text of <see cref="AiRefineRequest.Text"/>, in pieces.</summary>
    IAsyncEnumerable<string> RefineAsync(AiRefineRequest request, CancellationToken cancellationToken = default);

    Task<AiSenderPick?> PickSenderAsync(string prompt, IReadOnlyList<ComposerSender> among, CancellationToken cancellationToken = default);
}
