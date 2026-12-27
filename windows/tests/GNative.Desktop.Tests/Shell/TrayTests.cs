using GNative.Core.Mail;
using GNative.Desktop.Shell;

namespace GNative.Desktop.Tests.Shell;

/// <summary>Ported from MenuBarTextTests in SystemExtrasTests.swift (the menu bar item is the tray icon here).</summary>
public class TrayTextTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 41, 0, TimeSpan.Zero);
    private static readonly AccountId Account = new("a");

    private static LoginCodeArrival Arrival(string id, TimeSpan age, string code = "482913") =>
        new(Account, "t-" + id, id, "Forge", new LoginCodeKind.Code(code), Now - age);

    [Fact]
    public void TheCounterStopsAtFifty()
    {
        Assert.Equal(string.Empty, TrayText.Count(0));
        Assert.Equal("7", TrayText.Count(7));
        Assert.Equal("50", TrayText.Count(50));
        Assert.Equal("50+", TrayText.Count(51));
        Assert.Equal("50+", TrayText.Count(4_000));
        Assert.Equal(string.Empty, TrayText.Count(-3));
    }

    [Fact]
    public void TheTitleFollowsTheAppsWording()
    {
        Assert.Equal("No Unread Messages", TrayText.Title(0));
        Assert.Equal("1 Unread Message", TrayText.Title(1));
        Assert.Equal("7 Unread Messages", TrayText.Title(7));
        Assert.Equal("50 Unread Messages", TrayText.Title(50));
        Assert.Equal("50+ Unread Messages", TrayText.Title(51));
    }

    [Fact]
    public void TheToolTipNamesTheAppAndTheCount()
    {
        Assert.Equal("Copera Mail", TrayText.ToolTip(0));
        Assert.Equal("Copera Mail: 7 Unread Messages", TrayText.ToolTip(7));
    }

    [Fact]
    public void RecentCodesKeepFifteenMinutesNewestFirstWithoutRepeats()
    {
        var codes = new RecentCodes();
        codes.Record(Arrival("old", TimeSpan.FromMinutes(16)));
        codes.Record(Arrival("a", TimeSpan.FromMinutes(10)));
        codes.Record(Arrival("b", TimeSpan.FromMinutes(1)));
        codes.Record(Arrival("a", TimeSpan.FromMinutes(5), "111222"));
        var shown = codes.Current(Now);
        Assert.Equal(["b", "a"], shown.Select(item => item.MessageId));
        Assert.Equal(new LoginCodeKind.Code("111222"), shown[^1].Kind);
        Assert.Empty(codes.Current(Now.AddMinutes(20)));
    }

    [Fact]
    public void TheMenuListsAtMostEightCodes()
    {
        var codes = new RecentCodes();
        for (var index = 0; index < 12; index++)
        {
            codes.Record(Arrival("m" + index, TimeSpan.FromSeconds(index)));
        }

        Assert.Equal(8, codes.Current(Now).Count);
    }

    [Fact]
    public void ASixDigitCodeIsShownInTwoGroups()
    {
        Assert.Equal("482 913", Arrival("x", TimeSpan.Zero).DisplayCode);
        Assert.Equal("AB12", Arrival("x", TimeSpan.Zero, "AB12").DisplayCode);
        Assert.Equal("12345a", Arrival("x", TimeSpan.Zero, "12345a").DisplayCode);
        var link = Arrival("x", TimeSpan.Zero) with { Kind = new LoginCodeKind.Link(new Uri("https://login.example/x")) };
        Assert.Null(link.DisplayCode);
    }
}

public class TrayMenuTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 41, 0, TimeSpan.Zero);

    [Fact]
    public void TheMenuHasTheDesignedRowsInOrder()
    {
        var personal = new AccountId("p");
        var arrival = new LoginCodeArrival(personal, "t", "m", "GitHub", new LoginCodeKind.Code("482913"), Now);
        var link = new LoginCodeArrival(personal, "t2", "m2", "Notion", new LoginCodeKind.Link(new Uri("https://login.example/x")), Now.AddMinutes(-1));
        var menu = TrayMenu.Build(7, [new TrayAccountRow(personal, "Personal", 2, "GN.Tint.Tomato")], [arrival, link]);

        Assert.Equal("7 Unread Messages", Assert.IsType<TrayTitle>(menu[0]).Text);
        Assert.Equal("Personal, 2 unread", Assert.IsType<TrayAccountRow>(menu[1]).AutomationName);
        Assert.IsType<TraySeparator>(menu[2]);
        Assert.Equal("Codes from the last 15 minutes", Assert.IsType<TrayHeader>(menu[3]).Text);
        var code = Assert.IsType<TrayCodeRow>(menu[4]);
        Assert.Equal("482 913", code.Primary);
        Assert.Equal("GitHub · Copy Code", code.Secondary);
        var linkRow = Assert.IsType<TrayCodeRow>(menu[5]);
        Assert.Equal("Sign-in link", linkRow.Primary);
        Assert.Equal("Notion", linkRow.Secondary);
        Assert.Equal(
            ["New Message", "Check for Mail", "Open Copera Mail", "Settings…", "Quit Copera Mail"],
            menu.OfType<TrayCommandRow>().Select(row => row.Title));
    }

    [Fact]
    public void WithoutCodesTheSectionSaysSo()
    {
        var menu = TrayMenu.Build(0, [], []);
        Assert.Equal("No Unread Messages", ((TrayTitle)menu[0]).Text);
        Assert.Contains(menu, entry => entry is TrayHeader { Text: "No recent codes" });
        Assert.DoesNotContain(menu, entry => entry is TrayCodeRow);
    }
}
