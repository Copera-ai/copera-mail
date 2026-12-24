namespace GNative.Desktop.Auth;

/// <summary>Encrypts the bytes of a token file so they are only readable by the current user. The Windows implementation is DPAPI.</summary>
public interface ITokenProtector
{
    byte[] Protect(byte[] plain);

    /// <exception cref="System.Security.Cryptography.CryptographicException">The data was not protected for this user (or is damaged).</exception>
    byte[] Unprotect(byte[] protectedData);
}
