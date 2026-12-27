using GNative.Core.Mail;

namespace GNative.Desktop.Shell;

/// <summary>What a command row of the tray menu does.</summary>
public enum TrayAction
{
    NewMessage,
    CheckMail,
    OpenApp,
    Settings,
    Quit,
}

/// <summary>One row of the tray menu.</summary>
public abstract record TrayEntry;

public sealed record TrayTitle(string Text) : TrayEntry;

/// <summary>An account: its colour dot, its name and its unread count. Opens that account.</summary>
public sealed record TrayAccountRow(AccountId Account, string Name, int Unread, string TintKey) : TrayEntry
{
    public string AutomationName => Name + ", " + Unread + " unread";
}

public sealed record TraySeparator : TrayEntry;

public sealed record TrayHeader(string Text) : TrayEntry;

/// <summary>A recent code (or sign-in link): activating it copies the code or opens the link.</summary>
public sealed record TrayCodeRow(LoginCodeArrival Arrival) : TrayEntry
{
    public string Primary => Arrival.DisplayCode ?? TrayText.SignInLink;

    public string Secondary => Arrival.DisplayCode is null ? Arrival.Sender : Arrival.Sender + " · Copy Code";
}

public sealed record TrayCommandRow(string Title, TrayAction Action) : TrayEntry;

/// <summary>The menu of the tray icon (MenuBarContent.swift): unread total, one row per account, the codes of the last 15 minutes and the app's own commands.</summary>
public static class TrayMenu
{
    public static IReadOnlyList<TrayEntry> Build(
        int totalUnread, IReadOnlyList<TrayAccountRow> accounts, IReadOnlyList<LoginCodeArrival> codes)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(codes);
        var entries = new List<TrayEntry> { new TrayTitle(TrayText.Title(totalUnread)) };
        entries.AddRange(accounts);
        entries.Add(new TraySeparator());
        entries.Add(new TrayHeader(codes.Count == 0 ? TrayText.NoCodes : TrayText.CodesHeader));
        entries.AddRange(codes.Select(arrival => new TrayCodeRow(arrival)));
        entries.Add(new TraySeparator());
        entries.Add(new TrayCommandRow("New Message", TrayAction.NewMessage));
        entries.Add(new TrayCommandRow("Check for Mail", TrayAction.CheckMail));
        entries.Add(new TraySeparator());
        entries.Add(new TrayCommandRow("Open Copera Mail", TrayAction.OpenApp));
        entries.Add(new TrayCommandRow("Settings…", TrayAction.Settings));
        entries.Add(new TraySeparator());
        entries.Add(new TrayCommandRow("Quit Copera Mail", TrayAction.Quit));
        return entries;
    }
}
