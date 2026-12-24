using GNative.Core.Model;

namespace GNative.Core.Web;

/// <summary>How a message is drawn in the conversation.</summary>
public enum MessageDisplay
{
    /// <summary>40 px row: avatar, name, snippet, date.</summary>
    Collapsed,

    /// <summary>Open card with header, body and attachments.</summary>
    Card,
}

/// <summary>One row of the conversation column, after the long-conversation rule.</summary>
public abstract record ConversationEntry
{
    private ConversationEntry()
    {
    }

    public abstract string Id { get; }

    public sealed record Message(string MessageId, MessageDisplay Display) : ConversationEntry
    {
        public override string Id => MessageId;
    }

    /// <summary>"Show N earlier messages", with the people and the date range hidden behind it.</summary>
    public sealed record Earlier(ValueList<string> HiddenIds, string Participants, string Range) : ConversationEntry
    {
        public override string Id => $"earlier-{(HiddenIds.Count > 0 ? HiddenIds[0] : string.Empty)}-{HiddenIds.Count}";
    }
}

/// <summary>Style of a segment of the conversation line (mirrors the design component without depending on it).</summary>
public enum LineStyle
{
    Solid,
    Dashed,
}

/// <summary>State of the reply box, which decides the last segment of the line.</summary>
public enum ReplyState
{
    /// <summary>Nothing typed: the line ends dashed at the reply box.</summary>
    Idle,

    /// <summary>Text typed or box focused: the line reaches the box solid.</summary>
    InProgress,

    Sending,
    Failed,

    /// <summary>Offline: sends when the connection is back.</summary>
    QueuedOffline,
}

/// <summary>What stays visible and how the line runs. Pure logic (the views only draw it).</summary>
public static class ConversationLayout
{
    /// <summary>More than this many messages and the middle ones fold into "Show N earlier messages".</summary>
    public const int LongThreshold = 5;

    /// <summary>Messages kept at the end of a folded conversation: the two before the last (collapsed) and the last (open).</summary>
    public const int TailCount = 3;

    /// <summary>
    /// Ids open as cards at first: only the most recent message. A reply draft of mine is a one-line row, never the card that
    /// opens: the last real message is (a conversation that is only drafts opens its last one).
    /// </summary>
    public static IReadOnlySet<string> InitiallyOpen(IReadOnlyList<ConversationMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var target = messages.LastOrDefault(message => !message.IsDraft) ?? (messages.Count > 0 ? messages[^1] : null);
        return target is null ? new HashSet<string>() : new HashSet<string> { target.Id };
    }

    /// <summary>
    /// The rows to draw. Short conversations show every message (collapsed, except the open ones). A long one shows the first
    /// message, the "earlier" row and the last three, unless <paramref name="showEarlier"/> already unfolded it.
    /// </summary>
    public static IReadOnlyList<ConversationEntry> Entries(
        IReadOnlyList<ConversationMessage> messages, IReadOnlySet<string> open, bool showEarlier, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(open);
        ConversationEntry Entry(ConversationMessage message) =>
            new ConversationEntry.Message(message.Id, open.Contains(message.Id) ? MessageDisplay.Card : MessageDisplay.Collapsed);

        if (messages.Count <= LongThreshold || showEarlier)
        {
            return messages.Select(Entry).ToList();
        }

        var hidden = messages.Skip(1).Take(messages.Count - TailCount - 1).ToList();
        var first = hidden.Count > 0 ? hidden[0].Date : messages[0].Date;
        var last = hidden.Count > 0 ? hidden[^1].Date : first;
        var earlier = new ConversationEntry.Earlier(
            hidden.Select(message => message.Id).ToValueList(),
            ConversationFormatting.ParticipantsText(hidden.Select(message => message.Sender)),
            $"{ConversationFormatting.ShortDate(first, zone)} to {ConversationFormatting.ShortDate(last, zone)}");
        return [Entry(messages[0]), earlier, .. messages.Skip(messages.Count - TailCount).Select(Entry)];
    }

    /// <summary>
    /// Segments of the line: one between each pair of consecutive rows, plus the one from the last row to the reply box. Solid
    /// between messages; the last one is dashed until a reply is under way. In a brand-new draft there is nothing sent yet, so
    /// everything is dashed.
    /// </summary>
    public static IReadOnlyList<LineStyle> Line(int rowCount, ReplyState reply, bool isNewDraft)
    {
        if (rowCount <= 0)
        {
            return [];
        }

        if (isNewDraft)
        {
            return Enumerable.Repeat(LineStyle.Dashed, rowCount).ToList();
        }

        var segments = Enumerable.Repeat(LineStyle.Solid, rowCount - 1).ToList();
        segments.Add(reply == ReplyState.Idle ? LineStyle.Dashed : LineStyle.Solid);
        return segments;
    }

    /// <summary>The conversation is only a draft of mine: nothing was sent.</summary>
    public static bool IsNewDraft(IReadOnlyList<ConversationMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return messages.Count > 0 && messages.All(message => message.IsDraft);
    }
}
