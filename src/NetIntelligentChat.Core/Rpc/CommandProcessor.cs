using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace NetIntelligentChat.Core.Rpc
{
    /// <summary>What the chat has to know about cmd.exe, which runs the batch files npm installs.</summary>
    internal static class CommandProcessor
    {
        /// <summary>cmd.exe ignores a PATH with a longer value completely: "node is not recognized as an internal or external command".</summary>
        private const int MaxPath = 8191;

        /// <summary>Room for the folders that npx and npm put in front of PATH before they start cmd.exe again.</summary>
        private const int Reserve = 1000;

        /// <summary>Lossless for any bytes: a line read with it can be decoded again by <see cref="DecodeLine"/>.</summary>
        internal static readonly Encoding RawBytes = Encoding.GetEncoding("iso-8859-1");

        private static bool IsWindows => System.Environment.OSVersion.Platform == PlatformID.Win32NT;

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        /// <summary>
        /// Shortens the PATH of a process on Windows. Not only for batch files: an MCP server is often "cmd /c npx …", and engines start cmd.exe themselves.
        /// Call it after the environment is complete.
        /// </summary>
        internal static void FitPath(ProcessStartInfo info)
        {
            if (!IsWindows)
                return;
            var path = info.EnvironmentVariables["PATH"];
            var fitted = FitPath(path);
            if (!ReferenceEquals(path, fitted))
                info.EnvironmentVariables["PATH"] = fitted;
        }

        /// <summary>Leaves a PATH that is short enough alone; a longer one loses missing and repeated folders, then the folders that still do not fit.</summary>
        internal static string FitPath(string path)
        {
            if (path == null || path.Length <= MaxPath - Reserve)
                return path;

            // shortcut: folders that exist and still do not fit are lost from the end; choose by importance if someone has 8191 characters of real folders.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new StringBuilder();
            foreach (var entry in path.Split(Path.PathSeparator))
            {
                var folder = entry.Trim().Trim('"');
                if (!Directory.Exists(folder) || !seen.Add(folder.TrimEnd('\\', '/')) || result.Length + 1 + entry.Length > MaxPath)
                    continue;
                if (result.Length > 0)
                    result.Append(Path.PathSeparator);
                result.Append(entry);
            }
            return result.ToString();
        }

        /// <summary>
        /// The text of a line read with <see cref="RawBytes"/>. Engines write UTF-8, but the messages of cmd.exe and of older console programs are in the
        /// OEM code page of Windows; such text is practically never valid UTF-8.
        /// </summary>
        internal static string DecodeLine(string line)
        {
            var bytes = RawBytes.GetBytes(line);
            try
            {
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return DecodeOem(bytes) ?? Encoding.UTF8.GetString(bytes);
            }
        }

        // Not Encoding.GetEncoding: .NET (Core) does not know the OEM code pages unless the application registers them.
        private static string DecodeOem(byte[] bytes)
        {
            if (!IsWindows)
                return null;
            var length = MultiByteToWideChar(OemCodePage, 0, bytes, bytes.Length, null, 0);
            if (length <= 0)
                return null;
            var chars = new char[length];
            return MultiByteToWideChar(OemCodePage, 0, bytes, bytes.Length, chars, length) == length ? new string(chars) : null;
        }

        private const uint OemCodePage = 1; // CP_OEMCP

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int MultiByteToWideChar(uint codePage, uint flags, byte[] bytes, int byteCount, [Out] char[] chars, int charCount);
    }
}
