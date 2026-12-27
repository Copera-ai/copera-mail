using GNative.Core.Mail;

namespace GNative.Desktop.Shell;

/// <summary>The words and numbers of the tray icon and its menu (MenuBarText.swift).</summary>
public static class TrayText
{
    /// <summary>The counter stops here: more than this reads "50+".</summary>
    public const int MaxShown = 50;

    public const string CodesHeader = "Codes from the last 15 minutes";
    public const string NoCodes = "No recent codes";
    public const string SignInLink = "Sign-in link";

    /// <summary>Next to the icon (the tooltip, the badge): nothing without unread mail.</summary>
    public static string Count(int unread) => unread switch
    {
        <= 0 => string.Empty,
        <= MaxShown => unread.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => MaxShown.ToString(System.Globalization.CultureInfo.InvariantCulture) + "+",
    };

    /// <summary>The first line of the menu.</summary>
    public static string Title(int unread) => unread switch
    {
        <= 0 => "No Unread Messages",
        1 => "1 Unread Message",
        _ => Count(unread) + " Unread Messages",
    };

    /// <summary>The tooltip of the tray icon: the app name, then the unread total when there is one.</summary>
    public static string ToolTip(int unread) => unread <= 0 ? "Copera Mail" : "Copera Mail: " + Title(unread);
}

/// <summary>A sign-in code or link that arrived in a message.</summary>
public sealed record LoginCodeArrival(
    AccountId Account,
    string ThreadId,
    string MessageId,
    string Sender,
    LoginCodeKind Kind,
    DateTimeOffset ReceivedAt,
    string? SenderAddress = null)
{
    /// <summary>"482 913": a code of six digits is shown in two groups of three; other lengths as they are.</summary>
    public string? DisplayCode
    {
        get
        {
            if (Kind is not LoginCodeKind.Code { Value: var value })
            {
                return null;
            }

            return value.Length == 6 && value.All(char.IsDigit) ? value[..3] + " " + value[3..] : value;
        }
    }
}

/// <summary>What the arrival carries: a code to copy or a link to open.</summary>
public abstract record LoginCodeKind
{
    private LoginCodeKind()
    {
    }

    public sealed record Code(string Value) : LoginCodeKind;

    public sealed record Link(Uri Address) : LoginCodeKind;
}

/// <summary>The codes the tray menu lists: the last 15 minutes, newest first, at most eight, one per message.</summary>
public sealed class RecentCodes
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    public const int Limit = 8;

    private readonly List<LoginCodeArrival> _items = [];

    public void Record(LoginCodeArrival arrival)
    {
        ArgumentNullException.ThrowIfNull(arrival);
        _ = _items.RemoveAll(item => item.MessageId == arrival.MessageId && item.Account == arrival.Account);
        _items.Add(arrival);
        _items.Sort((left, right) => right.ReceivedAt.CompareTo(left.ReceivedAt));
        if (_items.Count > Limit * 2)
        {
            _items.RemoveRange(Limit * 2, _items.Count - Limit * 2);
        }
    }

    public IReadOnlyList<LoginCodeArrival> Current(DateTimeOffset now) =>
        [.. _items.Where(item => now - item.ReceivedAt <= Window).Take(Limit)];
}
