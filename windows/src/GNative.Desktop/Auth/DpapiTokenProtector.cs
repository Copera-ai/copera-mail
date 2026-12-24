using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace GNative.Desktop.Auth;

/// <summary>DPAPI (<see cref="ProtectedData"/>, scope CurrentUser) with an app-specific entropy, so another app of the same user cannot read the files.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiTokenProtector : ITokenProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("gnative.tokens.v1");

    public byte[] Protect(byte[] plain)
    {
        ArgumentNullException.ThrowIfNull(plain);
        return ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
    }

    public byte[] Unprotect(byte[] protectedData)
    {
        ArgumentNullException.ThrowIfNull(protectedData);
        return ProtectedData.Unprotect(protectedData, Entropy, DataProtectionScope.CurrentUser);
    }
}
