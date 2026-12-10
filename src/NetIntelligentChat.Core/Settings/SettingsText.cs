using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>
    /// Текстовое представление списков из окна настроек: «ИМЯ=значение» для переменных окружения и «Заголовок: значение» для заголовков HTTP.
    /// Значения секретов в окне показываются маской; если пользователь маску не трогал, сохраняется прежнее значение.
    /// </summary>
    public static class SettingsText
    {
        public const string Mask = "********";

        private static readonly Regex SecretName = new Regex("KEY|TOKEN|SECRET|PASSWORD|PASSWD|CREDENTIAL|AUTH", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool LooksSecret(string name) => !string.IsNullOrEmpty(name) && SecretName.IsMatch(name);

        public static string FormatEnvironment(IEnumerable<EnvVarSetting> items) =>
            string.Join("\n", (items ?? Enumerable.Empty<EnvVarSetting>()).Select(i => i.Name + "=" + (i.Secret ? Mask : i.Value)));

        public static List<EnvVarSetting> ParseEnvironment(string text, IEnumerable<EnvVarSetting> existing) =>
            Parse(text, existing, '=', autoSecret: true);

        public static string FormatHeaders(IEnumerable<EnvVarSetting> items) =>
            string.Join("\n", (items ?? Enumerable.Empty<EnvVarSetting>()).Select(i => i.Name + ": " + (i.Secret ? Mask : i.Value)));

        /// <summary>Значения заголовков всегда считаются секретами: там бывают ключи (api-key) и токены шлюзов.</summary>
        public static List<EnvVarSetting> ParseHeaders(string text, IEnumerable<EnvVarSetting> existing) =>
            Parse(text, existing, ':', autoSecret: false, forceSecret: true);

        /// <summary>Папки доступа в виде строк: «путь» (только чтение) или «путь ; запись».</summary>
        public static string FormatFolders(IEnumerable<FolderGrant> folders) =>
            string.Join("\n", (folders ?? Enumerable.Empty<FolderGrant>()).Select(f => f.Path + (f.Write ? " ; запись" : "")));

        public static List<FolderGrant> ParseFolders(string text)
        {
            var result = new List<FolderGrant>();
            foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
                    continue;
                var write = false;
                var at = line.LastIndexOf(';');
                if (at > 0)
                {
                    var flag = line.Substring(at + 1).Trim().ToLowerInvariant();
                    if (flag.StartsWith("запис", StringComparison.Ordinal) || flag == "write" || flag == "rw")
                    {
                        write = true;
                        line = line.Substring(0, at).Trim();
                    }
                    else if (flag.StartsWith("чтен", StringComparison.Ordinal) || flag == "read" || flag == "ro")
                    {
                        line = line.Substring(0, at).Trim();
                    }
                }
                if (line.Length > 0)
                    result.Add(new FolderGrant { Path = line.Trim('"'), Write = write });
            }
            return result;
        }

        private static List<EnvVarSetting> Parse(string text, IEnumerable<EnvVarSetting> existing, char separator, bool autoSecret, bool forceSecret = false)
        {
            var previous = (existing ?? Enumerable.Empty<EnvVarSetting>())
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var result = new List<EnvVarSetting>();
            foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
                    continue;
                var at = line.IndexOf(separator);
                if (at <= 0)
                    continue;
                var name = line.Substring(0, at).Trim();
                var value = line.Substring(at + 1).Trim();
                var secret = forceSecret || (autoSecret && LooksSecret(name));
                if (value == Mask && previous.TryGetValue(name, out var old))
                {
                    value = old.Value;
                    secret = secret || old.Secret;
                }
                else if (value == Mask)
                {
                    continue; // маска без прежнего значения: вводить нечего
                }
                result.Add(new EnvVarSetting { Name = name, Value = value, Secret = secret });
            }
            return result;
        }
    }
}
