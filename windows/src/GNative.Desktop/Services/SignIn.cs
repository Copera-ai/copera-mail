namespace GNative.Desktop.Services;

/// <summary>
/// The Google sign-in address of the flow in progress, so "Copy Link" and "Open the page again" can offer it when the browser opened the
/// wrong profile. The address holds the client id, the PKCE challenge and a one-time state: nothing that signs anyone in on its own.
/// </summary>
public sealed class SignInLinks
{
    private readonly object _gate = new();
    private Uri? _current;

    public Uri? Last
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public void Record(Uri address)
    {
        lock (_gate)
        {
            _current = address;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _current = null;
        }
    }
}

/// <summary>
/// <c>%USERPROFILE%\.config\gnative\test-accounts.toml</c>: the only accounts the dev tools may log into. Only the <c>accounts = [...]</c>
/// key counts (on one line or several); everything else is ignored (TestAccountAllowlist.swift).
/// </summary>
public sealed class TestAccountAllowlist
{
    public TestAccountAllowlist(IEnumerable<string> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        Accounts = accounts.Select(account => account.Trim().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
    }

    public static string DefaultFilePath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "gnative", "test-accounts.toml");

    public IReadOnlySet<string> Accounts { get; }

    public static TestAccountAllowlist Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var collected = new List<string>();
        var inList = false;
        foreach (var raw in text.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            var hash = raw.IndexOf('#', StringComparison.Ordinal);
            var line = hash >= 0 ? raw[..hash] : raw;
            var rest = line;
            if (!inList)
            {
                var trimmed = line.Trim();
                var equals = trimmed.IndexOf('=', StringComparison.Ordinal);
                if (!trimmed.StartsWith("accounts", StringComparison.Ordinal) || equals < 0)
                {
                    continue;
                }

                rest = trimmed[(equals + 1)..];
                inList = true;
            }

            var closes = rest.Contains(']', StringComparison.Ordinal);
            collected.AddRange(Quoted(rest));
            if (closes)
            {
                inList = false;
            }
        }

        return new TestAccountAllowlist(collected);
    }

    /// <summary>Null when the file is missing or unreadable.</summary>
    public static TestAccountAllowlist? Load(string? path = null)
    {
        try
        {
            return Parse(File.ReadAllText(path ?? DefaultFilePath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool Allows(string email) => Accounts.Contains(email.Trim().ToLowerInvariant());

    private static List<string> Quoted(string text)
    {
        var results = new List<string>();
        System.Text.StringBuilder? current = null;
        foreach (var character in text)
        {
            if (character == '"')
            {
                if (current is not null)
                {
                    results.Add(current.ToString());
                    current = null;
                }
                else
                {
                    current = new System.Text.StringBuilder();
                }
            }
            else
            {
                _ = current?.Append(character);
            }
        }

        return results;
    }
}
