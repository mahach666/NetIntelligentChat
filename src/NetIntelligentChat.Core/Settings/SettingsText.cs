using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>
    /// Text form of the lists in the settings window: "NAME=value" for environment variables and "Header: value" for HTTP headers.
    /// Secret values are shown masked in the window; if the user did not touch the mask, the previous value is kept.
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

        /// <summary>Header values always count as secrets: they may hold keys (api-key) and gateway tokens.</summary>
        public static List<EnvVarSetting> ParseHeaders(string text, IEnumerable<EnvVarSetting> existing) =>
            Parse(text, existing, ':', autoSecret: false, forceSecret: true);

        /// <summary>Access folders as lines: "path" (read only) or "path ; write".</summary>
        public static string FormatFolders(IEnumerable<FolderGrant> folders) =>
            string.Join("\n", (folders ?? Enumerable.Empty<FolderGrant>()).Select(f => f.Path + (f.Write ? " ; write" : "")));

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
                    // The Russian hint says «путь ; запись», so the Russian words are accepted too.
                    var flag = line.Substring(at + 1).Trim().ToLowerInvariant();
                    if (flag == "write" || flag == "rw" || flag == "запись")
                    {
                        write = true;
                        line = line.Substring(0, at).Trim();
                    }
                    else if (flag == "read" || flag == "ro" || flag == "чтение")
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
                    continue; // a mask without a previous value: nothing to enter
                }
                result.Add(new EnvVarSetting { Name = name, Value = value, Secret = secret });
            }
            return result;
        }
    }
}
