namespace GNative.Core.Web;

/// <summary>
/// The "Code Requested" banner at the top of a conversation: the sign-in code (or magic link) of the newest message that has one.
/// </summary>
public sealed record LoginCodeBanner(LoginCodeKind Kind, string MessageId, DateTimeOffset ReceivedAt, string SenderName, int CodeMessageCount = 1)
{
    /// <summary>The code or link of the newest message that has one. Drafts do not count. Null when no message has one.</summary>
    public static LoginCodeBanner? Latest(IReadOnlyList<ConversationMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        LoginCodeBanner? best = null;
        var count = 0;
        foreach (var message in messages)
        {
            if (message.IsDraft || message.Sender.IsMe)
            {
                continue;
            }

            LoginCodeKind kind;
            if (message.LoginCode is { } code)
            {
                kind = new LoginCodeKind.Code(code);
            }
            else if (message.LoginLink is { } link)
            {
                kind = new LoginCodeKind.Link(link);
            }
            else
            {
                continue;
            }

            count++;
            if (best is not null && best.ReceivedAt > message.Date)
            {
                continue;
            }

            best = new LoginCodeBanner(kind, message.Id, message.Date, message.Sender.DisplayName);
        }

        return best is null ? null : best with { CodeMessageCount = count };
    }

    /// <summary>"from the latest email" when the thread has several code emails; nothing when there is one.</summary>
    public string? Caption => CodeMessageCount > 1 ? "from the latest email" : null;

    /// <summary>The characters of a code in groups for display: six digits show as 3 + 3, eight as 4 + 4, anything else in one group.</summary>
    public static IReadOnlyList<string> Groups(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return code.Length switch
        {
            6 => [code[..3], code[3..]],
            8 => [code[..4], code[4..]],
            _ => [code],
        };
    }

    /// <summary>"Login code 8 1 1 5 2 3".</summary>
    public static string AccessibilityLabel(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return "Login code " + string.Join(' ', code.Select(c => c.ToString()));
    }
}

/// <summary>What the banner offers.</summary>
public abstract record LoginCodeKind
{
    private LoginCodeKind()
    {
    }

    public sealed record Code(string Value) : LoginCodeKind;

    public sealed record Link(Uri Url) : LoginCodeKind;
}
