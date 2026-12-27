using System.Security.Cryptography;
using System.Text;
using GNative.Core.Accounts;

namespace GNative.Desktop.Auth;

/// <summary>
/// One protected file per account: <c>&lt;directory&gt;\&lt;account&gt;.bin</c> holding the <c>{version: 2, kind: "appPassword", password}</c> document
/// after the <see cref="ISecretProtector"/> (DPAPI on Windows). Passwords never touch the disk in plain text and never reach a log.
/// Writes go through a temporary file, so a crash leaves either the old file or the new one.
/// </summary>
public sealed class FileAppPasswordStore : IAppPasswordStore
{
    private readonly string _directory;
    private readonly ISecretProtector _protector;

    public FileAppPasswordStore(string directory, ISecretProtector protector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(protector);
        _directory = directory;
        _protector = protector;
    }

    /// <summary>The store of the app: <c>%LOCALAPPDATA%\Copera Mail Data\credentials</c>, protected with DPAPI for the current user. Windows only.</summary>
    public static FileAppPasswordStore ForCurrentUser(Diagnostics.AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI credential files are only available on Windows.");
        }

        return new FileAppPasswordStore(Path.Combine(paths.DataRoot, "credentials"), new DpapiSecretProtector());
    }

    /// <summary>The file of an account: the normalized e-mail with every character outside <c>a-z 0-9 @ . _ - +</c> written as <c>%XXXX</c>.</summary>
    public string PathFor(string email)
    {
        var name = new StringBuilder();
        foreach (var character in AppPasswordCredential.NormalizedEmail(email))
        {
            if (char.IsAsciiLetterOrDigit(character) || character is '@' or '.' or '_' or '-' or '+')
            {
                name.Append(character);
            }
            else
            {
                name.Append('%').Append(((int)character).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return Path.Combine(_directory, name + ".bin");
    }

    public void Save(string email, string password)
    {
        var path = PathFor(email);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var data = _protector.Protect(AppPasswordCredential.Encode(password));
            Directory.CreateDirectory(_directory);
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            TryDelete(temporary);
            throw new AppPasswordException(AppPasswordErrorKind.Storage, error);
        }
    }

    public string? Load(string email)
    {
        var path = PathFor(email);
        byte[] data;
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            data = File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new AppPasswordException(AppPasswordErrorKind.Storage, error);
        }

        try
        {
            return AppPasswordCredential.Decode(_protector.Unprotect(data));
        }
        catch (CryptographicException error)
        {
            // Written by another Windows user or damaged: the same as a corrupt credential, the account asks for a new password.
            throw new AppPasswordException(AppPasswordErrorKind.Corrupt, error);
        }
    }

    public void Delete(string email)
    {
        try
        {
            File.Delete(PathFor(email));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new AppPasswordException(AppPasswordErrorKind.Storage, error);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The temporary file is garbage either way; the original error is the one worth reporting.
        }
    }
}
