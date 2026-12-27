namespace GNative.Desktop.Diagnostics;

/// <summary>
/// Where the app keeps its data: <c>%LOCALAPPDATA%\Copera Mail Data</c>. Not <c>%LOCALAPPDATA%\copera-mail</c>: Velopack empties the
/// install folder on update (docs/plans/windows.md section 4).
/// </summary>
public sealed record AppPaths(string DataRoot)
{
    public const string DataFolderName = "Copera Mail Data";

    public string Logs => Path.Combine(DataRoot, "logs");

    /// <summary>The saved views of the rail (<c>views.json</c>).</summary>
    public string Views => Path.Combine(DataRoot, "views.json");

    public static AppPaths ForCurrentUser() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataFolderName));
}
