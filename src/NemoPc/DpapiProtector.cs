using System.Security.Cryptography;
using NemoPc.Core.Storage;

namespace NemoPc;

/// <summary>Le jeton est chiffré avec DPAPI (lié au compte Windows) : illisible pour un autre utilisateur ou une copie du fichier.</summary>
internal sealed class DpapiProtector : ISecretProtector
{
    public byte[] Protect(byte[] plain) => ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] protectedData) => ProtectedData.Unprotect(protectedData, null, DataProtectionScope.CurrentUser);
}
