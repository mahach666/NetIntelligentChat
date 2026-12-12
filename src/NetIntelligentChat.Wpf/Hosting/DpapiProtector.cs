using System;
using System.Security.Cryptography;
using System.Text;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Wpf.Hosting
{
    /// <summary>Settings secrets are encrypted with DPAPI for the Windows account: the settings.json file cannot be decrypted on another computer or under another user.</summary>
    internal sealed class DpapiProtector : ISecretProtector
    {
        private readonly byte[] _entropy;

        /// <param name="entropy">An addition to the key: every host has its own, so that one application's data cannot be read by another.
        /// It must not be changed for a host that has already been released: the saved secrets would stop decrypting.</param>
        public DpapiProtector(string entropy)
        {
            _entropy = Encoding.UTF8.GetBytes(entropy);
        }

        public string Protect(string plain) =>
            Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), _entropy, DataProtectionScope.CurrentUser));

        public string Unprotect(string protectedValue) =>
            Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedValue), _entropy, DataProtectionScope.CurrentUser));
    }
}
