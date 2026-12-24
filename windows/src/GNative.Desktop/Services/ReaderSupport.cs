using System.Globalization;
using System.Text;
using System.Text.Json;
using GNative.Core.Web;
using GNative.Desktop.Reader;
using ComposerSendPhase = GNative.Desktop.Composer.SendPhase;
using CoreSendPhase = GNative.Core.Sync.SendPhase;

namespace GNative.Desktop.Services;

/// <summary>The senders whose remote images load without asking, kept in a small file between launches (the Mac keeps them in a preference).</summary>
public sealed class FileTrustedSenderStore : ITrustedSenderStore
{
    private readonly string _path;

    public FileTrustedSenderStore(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _path = path;
    }

    public IReadOnlyCollection<string> Load()
    {
        try
        {
            return File.Exists(_path) ? JsonSerializer.Deserialize<string[]>(File.ReadAllText(_path)) ?? [] : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    public void Save(IReadOnlyCollection<string> senders)
    {
        ArgumentNullException.ThrowIfNull(senders);
        try
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(senders.Order(StringComparer.Ordinal).ToArray()));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Losing the list only means asking again.
        }
    }
}

/// <summary>What the outbox reports, in the words of the composer.</summary>
public static class SendPhaseMap
{
    public static ComposerSendPhase Of(CoreSendPhase phase)
    {
        ArgumentNullException.ThrowIfNull(phase);
        return phase switch
        {
            CoreSendPhase.Pending => ComposerSendPhase.Pending,
            CoreSendPhase.Sending => ComposerSendPhase.Sending,
            CoreSendPhase.Waiting => ComposerSendPhase.Waiting,
            CoreSendPhase.Sent => ComposerSendPhase.Sent,
            CoreSendPhase.Failed => ComposerSendPhase.Failed,
            _ => ComposerSendPhase.Cancelled,
        };
    }
}

/// <summary>The text of a conversation the AI is shown (quick replies, summary): who said what, oldest first, the end kept when it is long.</summary>
public static class ThreadText
{
    public const int MaxCharacters = 12_000;

    public static string Of(ConversationContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var text = new StringBuilder();
        _ = text.Append("Subject: ").AppendLine(content.Subject);
        foreach (var message in content.Messages.Where(message => !message.IsDraft))
        {
            _ = text.AppendLine()
                .Append("From: ").AppendLine(message.Sender.IsMe ? "me" : message.Sender.DisplayName)
                .Append("Date: ").AppendLine(message.Date.ToString("u", CultureInfo.InvariantCulture))
                .AppendLine(message.PlainText.Trim());
        }

        var all = text.ToString();
        return all.Length <= MaxCharacters ? all : all[^MaxCharacters..];
    }
}

/// <summary>Where an attachment is saved and whether it may be opened straight from the reader.</summary>
public static class AttachmentFiles
{
    private static readonly HashSet<string> Risky = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".bat", ".cmd", ".com", ".scr", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".lnk", ".hta", ".reg",
        ".dll", ".jar", ".cpl", ".msc", ".msp", ".appx", ".msix", ".url", ".iso", ".vhd", ".chm", ".gadget", ".application",
    };

    /// <summary>The file name alone, without anything that would change the folder or that Windows refuses.</summary>
    public static string SafeName(string filename)
    {
        var name = Path.GetFileName((filename ?? string.Empty).Replace('\\', '/'));
        // The Windows set, whatever the platform the tests run on.
        var invalid = "<>:\"/\\|?*";
        name = string.Concat(name.Select(letter => letter < ' ' || invalid.Contains(letter, StringComparison.Ordinal) ? '_' : letter));

        name = name.Trim().TrimEnd('.', ' ');
        return name.Length == 0 ? "attachment" : name;
    }

    /// <summary>Executables and scripts are saved and revealed, never run from the reader.</summary>
    public static bool IsRisky(string filename) => Risky.Contains(Path.GetExtension(SafeName(filename)));

    /// <summary>"name.pdf", "name (2).pdf", ...: never overwrites a file.</summary>
    public static string UniquePath(string folder, string filename)
    {
        var name = SafeName(filename);
        var path = Path.Combine(folder, name);
        for (var n = 2; File.Exists(path); n++)
        {
            path = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}"));
        }

        return path;
    }
}

/// <summary>The one-click unsubscribe (RFC 8058): a POST to an https address, with nothing of the user in it.</summary>
public static class OneClickUnsubscribe
{
    public static async Task<bool> PostAsync(HttpClient http, Uri address, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(address);
        if (address.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        try
        {
            using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("List-Unsubscribe", "One-Click")]);
            using var response = await http.PostAsync(address, content, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }
}
