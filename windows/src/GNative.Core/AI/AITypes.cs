using System.Globalization;
using System.Text;

namespace GNative.Core.AI;

/// <summary>What is asked of the AI. It defines the model (short tasks use the small one) and the usual token limit.</summary>
public enum AITask
{
    /// <summary>E-mail draft (subject and body).</summary>
    Draft,

    /// <summary>Quick reply to a conversation.</summary>
    QuickReply,

    /// <summary>Summary of a message or conversation.</summary>
    Summarize,

    /// <summary>Three short replies, in JSON.</summary>
    SuggestReplies,

    /// <summary>"More ideas": more short replies, different from the ones already shown.</summary>
    MoreIdeas,

    /// <summary>"Compose From: Automatically select best account".</summary>
    ChooseSender,

    /// <summary>Rewrite a draft the user already has ("Polish", "Shorter", a free-form change).</summary>
    Refine,
}

public static class AITaskExtensions
{
    /// <summary>Short tasks (summary, suggestions, account choice) use the small model.</summary>
    public static bool IsShort(this AITask task) => task switch
    {
        AITask.Draft or AITask.QuickReply or AITask.Refine => false,
        _ => true,
    };

    /// <summary>The usual output token limit of the task.</summary>
    public static int DefaultMaxTokens(this AITask task) => task switch
    {
        AITask.Draft or AITask.Refine => 1024,
        AITask.QuickReply => 512,
        AITask.Summarize or AITask.SuggestReplies or AITask.MoreIdeas => 400,
        _ => 100,
    };
}

/// <summary>Author of a request message.</summary>
public enum AIRole
{
    User,
    Assistant,
}

/// <summary>A request message. The content never shows up in descriptions (it may be e-mail text).</summary>
public sealed record AIMessage(AIRole Role, string Content)
{
    public static AIMessage User(string content) => new(AIRole.User, content);

    public static AIMessage Assistant(string content) => new(AIRole.Assistant, content);

    /// <summary>The wire name of the role.</summary>
    public string RoleName => Role == AIRole.User ? "user" : "assistant";

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"AIMessage(role: {RoleName}, content: <{Encoding.UTF8.GetByteCount(Content)} bytes>)");
}

/// <summary>Reasoning effort. Each provider and model accepts a subset (see <see cref="ModelCaps"/>). The order is the effort order.</summary>
public enum Effort
{
    /// <summary>OpenAI only (<c>reasoning_effort</c>).</summary>
    Minimal,
    Low,
    Medium,
    High,
    XHigh,
    Max,

    /// <summary>Codex only.</summary>
    Ultra,
}

public static class EffortNames
{
    /// <summary>The wire name (<c>low</c>, <c>xhigh</c>...).</summary>
    public static string RawValue(this Effort effort) => effort switch
    {
        Effort.Minimal => "minimal",
        Effort.Low => "low",
        Effort.Medium => "medium",
        Effort.High => "high",
        Effort.XHigh => "xhigh",
        Effort.Max => "max",
        _ => "ultra",
    };

    /// <summary>The effort with that wire name, or null.</summary>
    public static Effort? Parse(string? raw) => raw switch
    {
        "minimal" => Effort.Minimal,
        "low" => Effort.Low,
        "medium" => Effort.Medium,
        "high" => Effort.High,
        "xhigh" => Effort.XHigh,
        "max" => Effort.Max,
        "ultra" => Effort.Ultra,
        _ => null,
    };
}

/// <summary>A request to a provider. Printing it shows sizes only, never the e-mail text.</summary>
/// <param name="Task">What is asked.</param>
/// <param name="System">The system prompt.</param>
/// <param name="Messages">The conversation.</param>
/// <param name="MaxTokens">Output token limit.</param>
/// <param name="Effort">Reasoning effort asked for; null leaves the model default (the field is not even sent). Each provider applies it only if the model supports it.</param>
/// <param name="Fast">Asks for fast mode (Anthropic API only, some models; costs double). Ignored where it does not exist.</param>
public sealed record AIRequest(
    AITask Task,
    string System,
    IReadOnlyList<AIMessage> Messages,
    int MaxTokens,
    Effort? Effort = null,
    bool Fast = false)
{
    public AIRequest WithEffort(Effort? effort) => this with { Effort = effort };

    public AIRequest WithFast(bool fast) => this with { Fast = fast };

    public override string ToString() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"AIRequest(task: {Task}, system: <{Encoding.UTF8.GetByteCount(System)} bytes>, messages: [{string.Join(", ", Messages)}], maxTokens: {MaxTokens}, effort: {Effort?.RawValue() ?? "nil"}, fast: {Fast})");
}

/// <summary>Which speed served (or should serve) the request.</summary>
public enum SpeedReport
{
    /// <summary><c>usage.speed = "standard"</c>.</summary>
    Standard,

    /// <summary><c>usage.speed = "fast"</c> (billed double).</summary>
    Fast,

    /// <summary>The fast request got a 429 and was repeated without <c>speed</c>; the answer comes in standard mode.</summary>
    FellBackToStandard,
}

/// <summary>A piece of the streamed answer.</summary>
public abstract record AIChunk
{
    private AIChunk()
    {
    }

    /// <summary>The end of the answer. Always the last item of a successful stream.</summary>
    public static AIChunk Done { get; } = new DoneChunk();

    /// <summary>New text (incremental; the Codex agent delivers the whole message at once).</summary>
    public static AIChunk Text(string value) => new TextChunk(value);

    /// <summary>The model that is answering, when the provider says. Comes before the first text.</summary>
    public static AIChunk Model(string name) => new ModelChunk(name);

    /// <summary>The speed that served the request (Anthropic API only). Comes before the first text.</summary>
    public static AIChunk Speed(SpeedReport report) => new SpeedChunk(report);

    public sealed record TextChunk(string Value) : AIChunk;

    public sealed record ModelChunk(string Name) : AIChunk;

    public sealed record SpeedChunk(SpeedReport Report) : AIChunk;

    public sealed record DoneChunk : AIChunk;
}

/// <summary>An AI provider.</summary>
public interface IAIProvider
{
    /// <summary>
    /// Starts the streamed answer. Nothing happens until the stream is iterated. Cancelling the token, or disposing the
    /// enumerator (leaving the <c>await foreach</c>), cancels the call: the connection is closed or the child process is killed.
    /// Every failure is an <see cref="AIException"/>.
    /// </summary>
    IAsyncEnumerable<AIChunk> Stream(AIRequest request, CancellationToken cancellationToken = default);

    /// <summary>"Test Connection": a minimal call that returns the model that answered.</summary>
    Task<string> TestAsync(CancellationToken cancellationToken = default);
}

/// <summary>Helpers over streams.</summary>
public static class AIStreams
{
    /// <summary>Joins the text of a stream. Fails with <see cref="AIException"/>.</summary>
    public static async Task<string> CollectTextAsync(IAsyncEnumerable<AIChunk> stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var text = new StringBuilder();
        await foreach (var chunk in stream.WithCancellation(cancellationToken))
        {
            if (chunk is AIChunk.TextChunk piece)
            {
                text.Append(piece.Value);
            }
        }

        return text.ToString();
    }

    /// <summary>A stream that fails right away with <paramref name="error"/>.</summary>
    internal static IAsyncEnumerable<AIChunk> Failing(AIError error) => FailingCore(error);

    private static async IAsyncEnumerable<AIChunk> FailingCore(AIError error)
    {
        await Task.CompletedTask;
        if (error is not null)
        {
            throw new AIException(error);
        }

        yield break;
    }
}

/// <summary>The minimal request of "Test Connection".</summary>
internal static class AIProbe
{
    public static AIRequest Request() =>
        new(AITask.Summarize, "Reply with the single word: ok", [AIMessage.User("ping")], 16);

    /// <summary>Consumes the minimal request's stream and returns the model reported (or <paramref name="fallback"/>).</summary>
    public static async Task<string> RunAsync(IAsyncEnumerable<AIChunk> stream, string fallback, CancellationToken cancellationToken)
    {
        string? model = null;
        await foreach (var chunk in stream.WithCancellation(cancellationToken))
        {
            if (chunk is AIChunk.ModelChunk named)
            {
                model = named.Name;
            }
        }

        return model ?? fallback;
    }
}
