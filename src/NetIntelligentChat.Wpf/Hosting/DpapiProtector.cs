using System;
using System.Security.Cryptography;
using System.Text;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Wpf.Hosting
{
    /// <summary>Секреты настроек шифруются DPAPI на учётную запись Windows: файл settings.json не расшифровать на другом компьютере или под другим пользователем.</summary>
    internal sealed class DpapiProtector : ISecretProtector
    {
        private readonly byte[] _entropy;

        /// <param name="entropy">Добавка к ключу: у каждого хозяина своя, чтобы данные одного приложения не читались другим.
        /// Менять её у уже выпущенного хозяина нельзя: сохранённые секреты перестанут расшифровываться.</param>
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
