using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    public class TextHygieneTests
    {
        private static readonly HashSet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".md", ".csproj", ".props", ".targets", ".yml", ".json", ".txt",
        };

        private static readonly HashSet<string> SkippedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".vs", "bin", "obj", "_site", "artifacts", "node_modules", "TestResults", "ui-preview",
        };

        [Fact]
        public void Text_files_are_utf8_without_control_characters_or_replacement_characters()
        {
            var root = RepositoryRoot();
            var bad = new List<string>();
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                if (!Extensions.Contains(Path.GetExtension(file)))
                    continue;
                var relative = file.Substring(root.Length + 1);
                if (HasSkippedDirectory(relative))
                    continue;
                string text;
                try
                {
                    text = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(file));
                }
                catch (DecoderFallbackException)
                {
                    bad.Add(relative + ": not valid UTF-8");
                    continue;
                }
                for (var i = 0; i < text.Length; i++)
                {
                    var c = text[i];
                    if ((c < 0x20 && c != '\t' && c != '\r' && c != '\n') || c == 0x7F || c == '\uFFFD')
                    {
                        var line = 1;
                        for (var j = 0; j < i; j++)
                        {
                            if (text[j] == '\n')
                                line++;
                        }
                        bad.Add(relative + ":" + line + ": U+" + ((int)c).ToString("X4"));
                        break;
                    }
                }
            }
            Assert.True(bad.Count == 0, "Text files with control characters, U+FFFD or invalid UTF-8:\n" + string.Join("\n", bad));
        }

        private static bool HasSkippedDirectory(string relativePath)
        {
            foreach (var part in relativePath.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (SkippedDirectories.Contains(part))
                    return true;
            }
            return false;
        }

        private static string RepositoryRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NetIntelligentChat.sln")))
                dir = dir.Parent;
            Assert.True(dir != null, "The repository root (NetIntelligentChat.sln) was not found.");
            return dir.FullName;
        }
    }
}
