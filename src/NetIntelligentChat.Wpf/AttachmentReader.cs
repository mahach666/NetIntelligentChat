using System;
using System.Collections.Generic;
#if NETFRAMEWORK
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
#endif
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Mcp;

namespace NetIntelligentChat.Wpf
{
    internal static class AttachmentReader
    {
        internal const int MaxFiles = 6;
        internal const int MaxChars = 60000;
        internal const int MaxBytes = 24 * 1024 * 1024;
        internal const string TextTypes = "*.txt;*.md;*.csv;*.tsv;*.json;*.xml;*.yaml;*.yml;*.log;*.cs;*.py;*.js;*.ts;*.sql;*.html;*.css;*.ini;*.toml;*.svg;*.dxf;*.ifc";
        internal const string Types = TextTypes + ";" + PictureTypes;
        internal const string PictureTypes = "*.jpg;*.jpeg;*.png;*.bmp"
#if NIC_WINDOWS_DOCUMENTS
            + ";*.pdf"
#endif
            ;

        internal static InvalidDataException Limit() => new InvalidDataException(
            Loc.F("Limit per message: {0} files or pages, {1} characters, {2} MB.", MaxFiles, MaxChars, MaxBytes / 1024 / 1024));

        internal static void Validate(IEnumerable<ChatAttachment> items)
        {
            if (items.Count() > MaxFiles || items.Sum(x => x.Text?.Length ?? 0) > MaxChars ||
                items.Sum(x => x.Image?.Data.Length ?? 0) > MaxBytes)
                throw Limit();
        }

        // The native picker can truncate a typed list at 259 characters. Parse explicit
        // path input separately and reject malformed lists before opening any file.
        internal static string[] ParsePaths(string input)
        {
            var files = new List<string>();
            foreach (var line in input.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var value = line.Trim();
                if (value.Length == 0)
                    continue;
                if (value[0] != '"')
                {
                    AddPath(value);
                    continue;
                }
                for (var i = 0; i < value.Length;)
                {
                    var end = value.IndexOf('"', i + 1);
                    if (value[i] != '"' || end < 0 || (end + 1 < value.Length && !char.IsWhiteSpace(value[end + 1])))
                        throw InvalidPaths();
                    AddPath(value.Substring(i + 1, end - i - 1));
                    i = end + 1;
                    while (i < value.Length && char.IsWhiteSpace(value[i]))
                        i++;
                }
            }
            return files.Count > 0 ? files.ToArray() : throw InvalidPaths();

            void AddPath(string path)
            {
                if (!IsAbsoluteFilePath(path))
                    throw InvalidPaths();
                if (files.Count >= MaxFiles)
                    throw Limit();
                files.Add(path);
            }

            InvalidDataException InvalidPaths() => new InvalidDataException(Loc.T("Full paths, one per line or in double quotes"));
        }

        private static bool IsAbsoluteFilePath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 3 || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
                path.IndexOf(':', 2) >= 0 || path.Contains("*") || path.Contains("?"))
                return false;
            if (path.StartsWith(@"\\", StringComparison.Ordinal))
            {
                var parts = path.Substring(2).Split('\\');
                return parts.Length >= 3 && parts[0] != "." && parts[0] != ".." && !path.Contains("/") &&
                    parts.All(part => part.Length > 0) && !parts[1].Equals("pipe", StringComparison.OrdinalIgnoreCase);
            }
            return ((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) &&
                path[1] == ':' && (path[2] == '\\' || path[2] == '/');
        }

#if NETFRAMEWORK
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
            FileMode mode, uint flags, IntPtr template);
#endif

        private static FileStream OpenAttachment(string path)
        {
#if NETFRAMEWORK
            // Older hosts can enforce MAX_PATH even for File.OpenRead with a verbatim prefix.
            // Keep host-wide path switches unchanged. Only prefix a validated absolute file path.
            if (path.Length >= 260)
            {
                path = path.Replace('/', '\\');
                if (path.Substring(2).Split('\\').Any(part => part.EndsWith(".", StringComparison.Ordinal) ||
                    part.EndsWith(" ", StringComparison.Ordinal)))
                    throw new InvalidDataException(Loc.T("Unsupported file format."));
                var extended = path.StartsWith(@"\\", StringComparison.Ordinal)
                    ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;
                const uint genericRead = 0x80000000;
                var handle = CreateFileW(extended, genericRead, FileShare.Read, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    var error = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    throw new IOException(Path.GetFileName(path) + " · " + new Win32Exception(error).Message);
                }
                try
                {
                    return new FileStream(handle, FileAccess.Read);
                }
                catch
                {
                    handle.Dispose();
                    throw;
                }
            }
#endif
            return File.OpenRead(path);
        }

        internal static byte[] ReadFile(string path)
        {
            if (!IsAbsoluteFilePath(path))
                throw new InvalidDataException(Loc.T("Unsupported file format."));
            var pattern = "*" + Path.GetExtension(path).ToLowerInvariant();
            if (!Types.Split(';').Contains(pattern))
                throw new InvalidDataException(Loc.T("Unsupported file format."));
            using (var file = OpenAttachment(path))
            {
                if (file.Length == 0 || file.Length > MaxBytes ||
                    (TextTypes.Split(';').Contains(pattern) && file.Length > MaxChars * 4))
                    throw Limit();
                var bytes = new byte[(int)file.Length];
                var offset = 0;
                while (offset < bytes.Length)
                {
                    var count = file.Read(bytes, offset, bytes.Length - offset);
                    if (count == 0)
                        throw new EndOfStreamException();
                    offset += count;
                }
                return bytes;
            }
        }

        internal static async Task<ChatAttachment> DecodeAsync(string name, byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes))
            {
                if (TextTypes.Split(';').Contains("*" + Path.GetExtension(name).ToLowerInvariant()))
                {
                    using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), true))
                    {
                        var text = reader.ReadToEnd();
                        if (text.IndexOf('\0') >= 0 || string.IsNullOrWhiteSpace(text))
                            throw new InvalidDataException(Loc.T("Unsupported file format."));
                        return new ChatAttachment(name, text);
                    }
                }
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand);
                return await ImageAsync(name, Encode(decoder.Frames[0])).ConfigureAwait(false);
            }
        }

        internal static byte[] Encode(BitmapSource source)
        {
            if (source == null || (long)source.PixelWidth * source.PixelHeight > 32000000)
                throw Limit();
            var scale = 2048.0 / Math.Max(source.PixelWidth, source.PixelHeight);
            if (scale < 1)
                source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var output = new MemoryStream())
            {
                encoder.Save(output);
                if (output.Length > MaxBytes)
                    throw Limit();
                return output.ToArray();
            }
        }

        internal static async Task<ChatAttachment> ImageAsync(string name, byte[] png, string text = null)
        {
#if NIC_WINDOWS_DOCUMENTS
            if (string.IsNullOrWhiteSpace(text))
                text = await WindowsDocument.OcrAsync(png).ConfigureAwait(false);
#else
            await Task.CompletedTask;
#endif
            return new ChatAttachment(name, text, new ToolImage("image/png", png));
        }
    }
}
