using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Rpc;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>
    /// npm programs on Windows are batch files that look for node in PATH through cmd.exe. It ignores the whole PATH when the value is longer than
    /// 8191 characters, and its own messages are in the OEM code page, not in UTF-8 (found with Codex, 2026-12-23).
    /// </summary>
    public class CommandProcessorTests
    {
        private static readonly string Separator = Path.PathSeparator.ToString();

        private static bool IsWindows => System.Environment.OSVersion.Platform == PlatformID.Win32NT;

        [DllImport("kernel32.dll")]
        private static extern uint GetOEMCP();

        private static string MissingFolders(string root, int length) =>
            string.Join(Separator, Enumerable.Range(0, length / (root.Length + 10) + 1).Select(i => Path.Combine(root, "gone" + i.ToString("D5"))));

        [Fact]
        public void A_path_that_the_command_processor_can_read_stays_as_it_is()
        {
            var path = string.Join(Separator, "relative", "/no/such/folder", "/no/such/folder", "");
            Assert.Same(path, CommandProcessor.FitPath(path));
            Assert.Null(CommandProcessor.FitPath((string)null));
        }

        [Fact]
        public void A_path_that_is_too_long_loses_missing_and_repeated_folders_and_keeps_the_order()
        {
            using (var first = new TempDirectory())
            using (var second = new TempDirectory())
            {
                var path = string.Join(Separator, second.Path, MissingFolders(first.Path, 9000), first.Path, second.Path + Path.DirectorySeparatorChar, "");
                Assert.Equal(second.Path + Separator + first.Path, CommandProcessor.FitPath(path));
            }
        }

        [Fact]
        public void A_path_of_existing_folders_that_is_still_too_long_is_cut_between_folders()
        {
            using (var dir = new TempDirectory())
            {
                var folders = Enumerable.Range(0, 100).Select(i => Path.Combine(dir.Path, new string('x', 90) + i.ToString("D3"))).ToArray();
                foreach (var folder in folders)
                    Directory.CreateDirectory(folder);

                var fitted = CommandProcessor.FitPath(string.Join(Separator, folders));

                Assert.InRange(fitted.Length, 8191 - folders[0].Length - 1, 8191);
                var kept = fitted.Split(Path.PathSeparator);
                Assert.Equal(folders.Take(kept.Length), kept);
            }
        }

        [Fact]
        public async Task A_batch_file_finds_a_program_in_a_path_that_is_too_long()
        {
            if (!IsWindows)
                return;
            using (var dir = new TempDirectory())
            {
                var tools = Directory.CreateDirectory(Path.Combine(dir.Path, "tools")).FullName;
                File.WriteAllText(Path.Combine(tools, "nic-tool.cmd"), "@echo found");
                var shim = Path.Combine(dir.Path, "shim.cmd");
                File.WriteAllText(shim, "@call nic-tool\r\n");
                var path = tools + Separator + MissingFolders(dir.Path, 9000);

                using (var engine = EngineProcess.Start(new EngineLaunch { FileName = shim, WorkingDirectory = dir.Path, Environment = { ["PATH"] = path } }))
                    Assert.Equal("found", await engine.Output.ReadLineAsync());

                // the usual form of an MCP server on Windows
                using (var engine = EngineProcess.Start(new EngineLaunch { FileName = System.Environment.GetEnvironmentVariable("ComSpec"), Arguments = new[] { "/c", "nic-tool" }, WorkingDirectory = dir.Path, Environment = { ["PATH"] = path } }))
                    Assert.Equal("found", await engine.Output.ReadLineAsync());

                var signIn = new TerminalSignInPlan { Allowed = true, FileName = shim };
                File.WriteAllText(shim, "@call nic-tool > signed-in.txt\r\n@exit /b 0\r\n"); // 0: a failure must not wait for a key in the console
                signIn.Environment["PATH"] = path;
                Assert.Equal(0, await EngineSignIn.RunTerminalAsync(signIn, dir.Path, TimeSpan.FromSeconds(30), CancellationToken.None));
                Assert.Equal("found", File.ReadAllText(Path.Combine(dir.Path, "signed-in.txt")).Trim());
            }
        }

        [Fact]
        public async Task Error_text_is_readable_in_UTF8_and_in_the_code_page_of_the_console()
        {
            using (var dir = new TempDirectory())
            {
                if (!IsWindows)
                    return;
                // 0xF1 before a space is not valid UTF-8; every OEM code page except UTF-8 itself has a character or a substitute for it.
                File.WriteAllBytes(Path.Combine(dir.Path, "oem.txt"), new byte[] { (byte)'a', 0xF1, (byte)' ', (byte)'b', 13, 10 });
                File.WriteAllText(Path.Combine(dir.Path, "utf8.txt"), "Привет, 世界\r\n", new UTF8Encoding(false));
                var shim = Path.Combine(dir.Path, "shim.cmd");
                File.WriteAllText(shim, "@type utf8.txt 1>&2\r\n@type oem.txt 1>&2\r\n");

                using (var engine = EngineProcess.Start(new EngineLaunch { FileName = shim, WorkingDirectory = dir.Path }))
                {
                    await engine.Output.ReadToEndAsync();
                    var lines = (await engine.FinalStderrAsync()).Split('\n');
                    Assert.Equal("Привет, 世界", lines[0]);
                    Assert.StartsWith("a", lines[1]);
                    Assert.EndsWith("b", lines[1]);
                    if (GetOEMCP() != 65001)
                        Assert.DoesNotContain('\uFFFD', lines[1]);
                }
            }
        }
    }
}
