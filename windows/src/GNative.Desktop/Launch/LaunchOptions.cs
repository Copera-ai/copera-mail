using System.Globalization;
using System.Net;
using GNative.Desktop.Design;

namespace GNative.Desktop.Launch;

/// <summary>
/// Command line of the app: <c>--theme light|dark</c> forces the theme (screenshots; default follows the system),
/// <c>--fixtures</c> uses the fictitious mailbox (without it the app reads the real accounts), <c>--data-dir PATH</c> keeps all data
/// (database, passwords, preferences) in that folder instead of <c>%LOCALAPPDATA%\Copera Mail Data</c> (rehearsals and screenshots never touch the real data),
/// <c>--size WIDTHxHEIGHT</c> sizes the window, <c>--update-feed http://127.0.0.1:PORT/</c> reads updates from a server on this machine
/// for this run only (rehearsals; local <c>http</c> only), <c>--threads N</c> fills the fixture mailbox with N generated conversations
/// (list stress runs; `--fake-update` shows a fictitious ready update; `--show-original` opens Show Original on a fictitious message; `--account-settings` opens the first account's Settings page; without it the hand-written fixtures are used). <c>win run</c> cannot pass environment variables, so everything is an argument.
/// </summary>
public sealed record LaunchOptions
{
    /// <summary>Upper bound of <c>--threads</c>, so a typo cannot ask for gigabytes.</summary>
    public const int MaxThreads = 1_000_000;

    public GnTheme? Theme { get; init; }

    /// <summary>The fictitious mailbox instead of the accounts. Off by default: the app is live.</summary>
    public bool Fixtures { get; init; }

    /// <summary>Where the data lives for this run, or null for <c>%LOCALAPPDATA%\Copera Mail Data</c>.</summary>
    public string? DataDirectory { get; init; }

    public (int Width, int Height)? WindowSize { get; init; }

    /// <summary>Number of generated fictitious conversations (1 to 1,000,000), or null for the hand-written fixtures.</summary>
    public int? ThreadCount { get; init; }

    /// <summary>A feed on this machine (local <c>http</c> only), or null for the real one.</summary>
    public string? UpdateFeed { get; init; }

    /// <summary>Pretends that a fictitious update with sample notes is ready (screenshots of the update window).</summary>
    public bool FakeUpdate { get; init; }

    /// <summary>
    /// Shows server-sized numbers in the fixture mailbox (sidebar counts, list header totals and a download progress line in the footer)
    /// for the screenshots of the real mailbox counts. Implies <c>--fixtures</c>.
    /// </summary>
    public bool ServerCounts { get; init; }

    /// <summary>Opens the Show Original window on a fictitious message (screenshots). Implies <c>--fixtures</c>.</summary>
    public bool ShowOriginal { get; init; }

    /// <summary>Opens Settings on the first account's page (screenshots). Implies <c>--fixtures</c>.</summary>
    public bool AccountSettings { get; init; }

    /// <summary>Arguments that were not understood; the app ignores them but tests can see them.</summary>
    public IReadOnlyList<string> Unrecognized { get; init; } = [];

    public static LaunchOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var options = new LaunchOptions();
        var unrecognized = new List<string>();
        for (var index = 0; index < args.Count; index++)
        {
            var arg = args[index];
            switch (arg.ToLowerInvariant())
            {
                case "--theme" when index + 1 < args.Count && TryTheme(args[index + 1], out var theme):
                    options = options with { Theme = theme };
                    index++;
                    break;
                case "--fixtures":
                    options = options with { Fixtures = true };
                    break;
                case "--data-dir" when index + 1 < args.Count && args[index + 1].Length > 0:
                    options = options with { DataDirectory = args[index + 1] };
                    index++;
                    break;
                case "--size" when index + 1 < args.Count && TrySize(args[index + 1], out var size):
                    options = options with { WindowSize = size };
                    index++;
                    break;
                case "--update-feed" when index + 1 < args.Count && IsLocalServer(args[index + 1]):
                    options = options with { UpdateFeed = args[index + 1] };
                    index++;
                    break;
                case "--server-counts":
                    options = options with { ServerCounts = true, Fixtures = true };
                    break;
                case "--show-original":
                    options = options with { ShowOriginal = true, Fixtures = true };
                    break;
                case "--account-settings":
                    options = options with { AccountSettings = true, Fixtures = true };
                    break;
                case "--fake-update":
                    options = options with { FakeUpdate = true };
                    break;
                case "--threads" when index + 1 < args.Count && TryCount(args[index + 1], out var count):
                    options = options with { ThreadCount = count, Fixtures = true };
                    index++;
                    break;
                default:
                    unrecognized.Add(arg);
                    break;
            }
        }

        return options with { Unrecognized = unrecognized };
    }

    /// <summary>
    /// The address itself, not a name (what a name means is configurable), over plain <c>http</c>, with no user part, which
    /// can make a URL look local. It can never point the app at another computer.
    /// </summary>
    internal static bool IsLocalServer(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp && uri.UserInfo.Length == 0
        && IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && IsThisMachine(address);

    /// <summary>127.0.0.0/8 and ::1 (an IPv4 address inside an IPv6 one counts as the IPv4 one).</summary>
    private static bool IsThisMachine(IPAddress address)
    {
        var plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return plain.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            ? plain.GetAddressBytes()[0] == 127
            : plain.Equals(IPAddress.Parse("::1"));
    }

    private static bool TryTheme(string text, out GnTheme theme)
    {
        switch (text.ToLowerInvariant())
        {
            case "light":
                theme = GnTheme.Light;
                return true;
            case "dark":
                theme = GnTheme.Dark;
                return true;
            default:
                theme = default;
                return false;
        }
    }

    private static bool TryCount(string text, out int count) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out count) && count is >= 1 and <= MaxThreads;

    private static bool TrySize(string text, out (int Width, int Height) size)
    {
        size = default;
        var parts = text.ToLowerInvariant().Split('x');
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var width)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var height)
            || width < 200 || height < 200 || width > 10_000 || height > 10_000)
        {
            return false;
        }

        size = (width, height);
        return true;
    }
}
