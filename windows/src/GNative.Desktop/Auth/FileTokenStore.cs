using System.Security.Cryptography;
using System.Text;
using GNative.Core.Auth;

namespace GNative.Desktop.Auth;

/// <summary>
/// One protected file per account: <c>&lt;directory&gt;\&lt;account&gt;.bin</c> holding the credential JSON of <see cref="StoredCredential"/> after the
/// <see cref="ITokenProtector"/> (DPAPI on Windows). Tokens never touch the disk in plain text. Writes go through a temporary file, so a crash
/// leaves either the old file or the new one.
/// </summary>
public sealed class FileTokenStore : ITokenStore
{
    private readonly string _directory;
    private readonly ITokenProtector _protector;

    public FileTokenStore(string directory, ITokenProtector protector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(protector);
        _directory = directory;
        _protector = protector;
    }

    /// <summary>The store of the app: <c>%LOCALAPPDATA%\gnative Data\tokens</c>, protected with DPAPI for the current user. Windows only.</summary>
    public static FileTokenStore ForCurrentUser(Diagnostics.AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI token files are only available on Windows.");
        }

        return new FileTokenStore(Path.Combine(paths.DataRoot, "tokens"), new DpapiTokenProtector());
    }

    /// <summary>The file of an account: the normalized e-mail with every character outside <c>a-z 0-9 @ . _ - +</c> written as <c>%XXXX</c>.</summary>
    public string PathFor(string account)
    {
        var name = new StringBuilder();
        foreach (var c in AccountKey.Normalize(account))
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '@' or '.' or '_' or '-' or '+')
            {
                name.Append(c);
            }
            else
            {
                name.Append('%').Append(((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return Path.Combine(_directory, name + ".bin");
    }

    public void Save(string account, StoredCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        var path = PathFor(account);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var data = _protector.Protect(credential.Encode());
            Directory.CreateDirectory(_directory);
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            TryDelete(temporary);
            throw new StoreException(StoreErrorKind.Storage, "could not write the token file", error);
        }
    }

    public StoredCredential? Load(string account)
    {
        var path = PathFor(account);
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
            throw new StoreException(StoreErrorKind.Storage, "could not read the token file", error);
        }

        try
        {
            return StoredCredential.Decode(_protector.Unprotect(data));
        }
        catch (CryptographicException error)
        {
            // Written by another Windows user or damaged: the same as a corrupt credential, the account signs in again.
            throw new StoreException(StoreErrorKind.Corrupt, "the token file cannot be decrypted", error);
        }
    }

    public void Delete(string account)
    {
        try
        {
            File.Delete(PathFor(account));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new StoreException(StoreErrorKind.Storage, "could not delete the token file", error);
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
