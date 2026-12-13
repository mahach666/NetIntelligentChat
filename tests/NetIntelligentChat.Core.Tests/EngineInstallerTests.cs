using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>The "Install" button of the catalog programs: what it would run, and how a run ends (success, failure, timeout, cancel).</summary>
    [Collection("Loc")]
    public class EngineInstallerTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "nic-installer-" + Guid.NewGuid().ToString("N"));

        public EngineInstallerTests()
        {
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_root, true);
            }
            catch (IOException)
            {
            }
        }

        private static string FakeEngineDll => Path.Combine(AppContext.BaseDirectory, "fake-engine", "NetIntelligentChat.FakeEngine.dll");

        private EngineInstallPlan PlanRunning(params string[] arguments) => new EngineInstallPlan
        {
            Allowed = true,
            FileName = "dotnet",
            Arguments = new[] { FakeEngineDll }.Concat(arguments).ToArray(),
            Prefix = Path.Combine(_root, "prefix"),
        };

        [Fact]
        public void Prefix_is_inside_the_data_folder_of_the_chat()
        {
            var paths = new ChatPaths(_root);
            Assert.Equal(Path.Combine(_root, "engines", "npm"), EngineInstaller.PrefixOf(paths));
        }

        [Fact]
        public void A_program_that_is_not_an_npm_package_cannot_be_installed_by_the_chat()
        {
            var engine = new CliEngine { Id = "tool", Name = "Tool", InstallHint = "Download it from the vendor." };
            var plan = EngineInstaller.Plan(engine, new ChatPaths(_root), "", new string[0]);
            Assert.False(plan.Allowed);
            Assert.Contains("Tool", plan.Reason);
            Assert.Contains("Download it from the vendor.", plan.Reason);
        }

        [Fact]
        public void Without_npm_the_plan_says_to_install_Node()
        {
            var engine = new CliEngine { Id = "tool", Name = "Tool", NpxPackage = "@vendor/tool" };
            var plan = EngineInstaller.Plan(engine, new ChatPaths(_root), "", new string[0]);
            Assert.False(plan.Allowed);
            Assert.Contains("Node.js", plan.Reason);
        }

        [Fact]
        public void With_npm_the_plan_installs_into_the_private_prefix_only()
        {
            var bin = Path.Combine(_root, "node");
            Directory.CreateDirectory(bin);
            var npm = Path.Combine(bin, "npm.cmd");
            File.WriteAllText(npm, "");

            var engine = new CliEngine { Id = "tool", Name = "Tool", NpxPackage = "@vendor/tool@1.2.3" };
            var paths = new ChatPaths(_root);
            var plan = EngineInstaller.Plan(engine, paths, "", new[] { bin });

            Assert.True(plan.Allowed);
            Assert.Equal(npm, plan.FileName);
            Assert.Equal(new[] { "install", "-g", "--prefix", EngineInstaller.PrefixOf(paths), "@vendor/tool@1.2.3", "--no-audit", "--no-fund", "--loglevel=error" }, plan.Arguments);
            Assert.StartsWith("npm.cmd install -g --prefix", plan.CommandLine);
        }

        [Fact]
        public async Task A_finished_installation_is_a_success_and_creates_the_prefix()
        {
            var plan = PlanRunning();
            var result = await EngineInstaller.RunAsync(plan, TimeSpan.FromSeconds(60), CancellationToken.None);
            Assert.True(result.Succeeded);
            Assert.True(Directory.Exists(plan.Prefix));
        }

        [Fact]
        public async Task A_failed_installation_returns_what_the_program_printed()
        {
            var result = await EngineInstaller.RunAsync(PlanRunning("--die-now"), TimeSpan.FromSeconds(60), CancellationToken.None);
            Assert.False(result.Succeeded);
            Assert.Contains("boom", result.Output);
        }

        [Fact]
        public async Task An_installation_that_never_ends_is_stopped_at_the_time_limit()
        {
            var result = await EngineInstaller.RunAsync(PlanRunning("--hang"), TimeSpan.FromSeconds(3), CancellationToken.None);
            Assert.False(result.Succeeded);
            Assert.Contains("did not finish", result.Output);
        }

        [Fact]
        public async Task Cancelling_stops_the_installation()
        {
            using (var cancellation = new CancellationTokenSource())
            {
                var running = EngineInstaller.RunAsync(PlanRunning("--hang"), TimeSpan.FromMinutes(5), cancellation.Token);
                await Task.Delay(1500);
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
            }
        }

        [Fact]
        public async Task A_plan_that_is_not_allowed_is_not_run()
        {
            var plan = new EngineInstallPlan { Allowed = false, Reason = "no npm" };
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => EngineInstaller.RunAsync(plan, TimeSpan.FromSeconds(5), CancellationToken.None));
            Assert.Equal("no npm", error.Message);
        }

        // ---- programs that are not npm packages ----

        [Fact]
        public void OpenCode_and_Goose_come_as_checked_archives_into_the_bin_folder_of_the_chat()
        {
            var paths = new ChatPaths(_root);
            foreach (var id in new[] { "opencode", "goose" })
            {
                var plan = EngineInstaller.PlanProgram(id, id, paths, "", new string[0], windows: true);
                Assert.True(plan.Allowed, plan.Reason);
                Assert.NotNull(plan.Download);
                Assert.StartsWith("https://github.com/", plan.Download.Url);
                Assert.Equal(64, plan.Download.Sha256.Length);
                Assert.Equal(Path.Combine(_root, "engines", "bin"), plan.Download.TargetDirectory);
                Assert.Equal(plan.Download.TargetDirectory, plan.Destination);
                Assert.Contains(plan.Download.Url, plan.CommandLine);
                Assert.Contains("checksum", plan.CommandLine);
            }
            Assert.Equal("opencode.exe", EngineInstaller.PlanProgram("opencode", "OpenCode", paths, "", new string[0], windows: true).Download.TargetFileName);
            Assert.Equal("goose-package/goose.exe", EngineInstaller.PlanProgram("goose", "Goose", paths, "", new string[0], windows: true).Download.Entry);
        }

        [Fact]
        public void Cursor_and_Junie_run_the_vendors_own_installation_script_and_say_so()
        {
            var paths = new ChatPaths(_root);
            var cursor = EngineInstaller.PlanProgram("cursor", "Cursor Agent", paths, "", new string[0], windows: true);
            var junie = EngineInstaller.PlanProgram("junie", "Junie", paths, "", new string[0], windows: true);
            Assert.True(cursor.Allowed);
            Assert.Equal("powershell.exe", cursor.FileName);
            Assert.Contains("irm 'https://cursor.com/install?win32=true' | iex", cursor.CommandLine);
            Assert.Contains("irm 'https://junie.jetbrains.com/install.ps1' | iex", junie.CommandLine);
            Assert.Contains("-ExecutionPolicy Bypass", cursor.CommandLine);
            Assert.Contains("user profile", cursor.Destination);
        }

        [Fact]
        public void Mistral_Vibe_is_installed_with_uv_and_uv_is_installed_first_when_it_is_missing()
        {
            var paths = new ChatPaths(_root);
            var without = EngineInstaller.PlanProgram("vibe", "Mistral Vibe", paths, "", new string[0], windows: true);
            Assert.True(without.Allowed);
            Assert.NotNull(without.Before);
            Assert.Contains("https://astral.sh/uv/install.ps1", without.Before.CommandLine);
            Assert.Equal(new[] { "tool", "install", "--python", "3.14", "mistral-vibe" }, without.Arguments);
            Assert.Equal(2, without.CommandLine.Split('\n').Length);
            Assert.StartsWith("uv tool install", without.CommandLine.Split('\n')[1]);

            var bin = Path.Combine(_root, "uvbin");
            Directory.CreateDirectory(bin);
            var uv = Path.Combine(bin, "uv.exe");
            File.WriteAllText(uv, "");
            var with = EngineInstaller.PlanProgram("vibe", "Mistral Vibe", paths, "", new[] { bin }, windows: true);
            Assert.Null(with.Before);
            Assert.Equal(uv, with.FileName);
            Assert.Single(with.CommandLine.Split('\n'));
        }

        [Fact]
        public void The_catalog_entries_use_these_plans_unless_the_user_replaced_the_entry()
        {
            var paths = new ChatPaths(_root);
            var builtIn = CliCatalog.BuiltIn.First(e => e.Id == "cursor");
            Assert.True(EngineInstaller.CanInstall(builtIn));
            Assert.True(EngineInstaller.Plan(builtIn, paths, "", new string[0], windows: true).Allowed);

            var replaced = new CliEngine { Id = "cursor", Name = "My Cursor", FromUser = true };
            Assert.False(EngineInstaller.CanInstall(replaced));
            Assert.False(EngineInstaller.Plan(replaced, paths, "", new string[0], windows: true).Allowed);

            Assert.True(EngineInstaller.CanInstall("opencode"));
            Assert.True(EngineInstaller.CanInstall("goose"));
            Assert.False(EngineInstaller.CanInstall("custom"));
        }

        [Fact]
        public void Every_built_in_catalog_program_has_an_Install_button()
        {
            var installable = CliCatalog.BuiltIn.Where(EngineInstaller.CanInstall).Select(e => e.Id).OrderBy(i => i).ToArray();
            Assert.Equal(CliCatalog.BuiltIn.Select(e => e.Id).OrderBy(i => i).ToArray(), installable);
        }

        [Fact]
        public void Outside_Windows_the_chat_does_not_run_the_Windows_installers()
        {
            var plan = EngineInstaller.PlanProgram("opencode", "OpenCode", new ChatPaths(_root), "", new string[0], windows: false);
            Assert.False(plan.Allowed);
            Assert.Contains("Windows", plan.Reason);
        }

        // ---- the archive download, against a real loopback server ----

        private static byte[] Zip(string entry, string content)
        {
            using (var memory = new MemoryStream())
            {
                using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
                using (var writer = new StreamWriter(archive.CreateEntry(entry).Open()))
                    writer.Write(content);
                return memory.ToArray();
            }
        }

        private static string Sha256(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2")));
        }

        private sealed class Server : IDisposable
        {
            private readonly HttpListener _listener = new HttpListener();
            private readonly Task _loop;

            public Server(byte[] body, int status = 200)
            {
                for (var port = 40000 + new Random().Next(2000); ; port++)
                {
                    try
                    {
                        Url = "http://127.0.0.1:" + port + "/tool.zip";
                        _listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
                        _listener.Start();
                        break;
                    }
                    catch (HttpListenerException)
                    {
                        _listener.Prefixes.Clear();
                    }
                }
                _loop = Task.Run(async () =>
                {
                    while (_listener.IsListening)
                    {
                        HttpListenerContext context;
                        try
                        {
                            context = await _listener.GetContextAsync();
                        }
                        catch (Exception ex) when (ex is HttpListenerException || ex is ObjectDisposedException || ex is InvalidOperationException)
                        {
                            return;
                        }
                        context.Response.StatusCode = status;
                        if (status == 200)
                            await context.Response.OutputStream.WriteAsync(body, 0, body.Length);
                        context.Response.Close();
                    }
                });
            }

            public string Url { get; }

            public void Dispose() => _listener.Close();
        }

        private EngineInstallPlan DownloadPlan(string url, byte[] zip, string entry = "pkg/tool.exe", string sha = null) => new EngineInstallPlan
        {
            Allowed = true,
            Prefix = Path.Combine(_root, "engines"),
            Download = new EngineDownload
            {
                Url = url,
                Sha256 = sha ?? Sha256(zip),
                Entry = entry,
                TargetFileName = "tool.exe",
                TargetDirectory = Path.Combine(_root, "engines", "bin"),
                Megabytes = 1,
            },
        };

        [Fact]
        public async Task A_download_with_the_right_checksum_unpacks_only_the_named_file()
        {
            var zip = Zip("pkg/tool.exe", "the program");
            using (var server = new Server(zip))
            {
                var plan = DownloadPlan(server.Url, zip);
                var result = await EngineInstaller.RunAsync(plan, TimeSpan.FromSeconds(30), CancellationToken.None);
                Assert.True(result.Succeeded, result.Output);
                var target = Path.Combine(plan.Download.TargetDirectory, "tool.exe");
                Assert.Equal(target, result.Output);
                Assert.Equal("the program", File.ReadAllText(target));
                Assert.Equal(new[] { target }, Directory.GetFiles(plan.Download.TargetDirectory));
                Assert.Empty(Directory.GetFiles(plan.Prefix));
            }
        }

        [Fact]
        public async Task A_second_installation_replaces_the_program_that_was_there()
        {
            var first = Zip("pkg/tool.exe", "old");
            var second = Zip("pkg/tool.exe", "new");
            using (var one = new Server(first))
            using (var two = new Server(second))
            {
                Assert.True((await EngineInstaller.RunAsync(DownloadPlan(one.Url, first), TimeSpan.FromSeconds(30), CancellationToken.None)).Succeeded);
                var plan = DownloadPlan(two.Url, second);
                Assert.True((await EngineInstaller.RunAsync(plan, TimeSpan.FromSeconds(30), CancellationToken.None)).Succeeded);
                Assert.Equal("new", File.ReadAllText(Path.Combine(plan.Download.TargetDirectory, "tool.exe")));
            }
        }

        [Fact]
        public async Task A_file_that_does_not_match_the_checksum_is_not_used()
        {
            var zip = Zip("pkg/tool.exe", "tampered");
            using (var server = new Server(zip))
            {
                var plan = DownloadPlan(server.Url, zip, sha: new string('0', 64));
                var result = await EngineInstaller.RunAsync(plan, TimeSpan.FromSeconds(30), CancellationToken.None);
                Assert.False(result.Succeeded);
                Assert.Contains("checksum", result.Output);
                Assert.False(File.Exists(Path.Combine(plan.Download.TargetDirectory, "tool.exe")));
                Assert.Empty(Directory.GetFiles(plan.Prefix)); // the downloaded file is removed
            }
        }

        [Fact]
        public async Task An_archive_without_the_expected_file_installs_nothing()
        {
            var zip = Zip("other/tool.exe", "x");
            using (var server = new Server(zip))
            {
                var plan = DownloadPlan(server.Url, zip);
                var result = await EngineInstaller.RunAsync(plan, TimeSpan.FromSeconds(30), CancellationToken.None);
                Assert.False(result.Succeeded);
                Assert.Contains("pkg/tool.exe", result.Output);
                Assert.False(File.Exists(Path.Combine(plan.Download.TargetDirectory, "tool.exe")));
            }
        }

        [Fact]
        public async Task A_file_that_is_not_an_archive_is_reported_plainly()
        {
            var bytes = new byte[] { 1, 2, 3, 4, 5 };
            using (var server = new Server(bytes))
            {
                var result = await EngineInstaller.RunAsync(DownloadPlan(server.Url, bytes), TimeSpan.FromSeconds(30), CancellationToken.None);
                Assert.False(result.Succeeded);
                Assert.Contains("not a valid archive", result.Output);
            }
        }

        [Fact]
        public async Task A_server_error_is_reported_with_its_code()
        {
            using (var server = new Server(new byte[0], status: 404))
            {
                var result = await EngineInstaller.RunAsync(DownloadPlan(server.Url, new byte[0]), TimeSpan.FromSeconds(30), CancellationToken.None);
                Assert.False(result.Succeeded);
                Assert.Contains("404", result.Output);
            }
        }

        [Fact]
        public async Task Only_https_downloads_are_made_loopback_http_is_for_tests()
        {
            var plan = DownloadPlan("http://example.com/tool.zip", new byte[0]);
            var result = await EngineInstaller.RunAsync(plan, TimeSpan.FromSeconds(30), CancellationToken.None);
            Assert.False(result.Succeeded);
            Assert.False(File.Exists(Path.Combine(plan.Download.TargetDirectory, "tool.exe")));
        }

        [Fact]
        public async Task When_the_first_step_fails_the_second_one_does_not_run()
        {
            var plan = new EngineInstallPlan
            {
                Allowed = true,
                Prefix = Path.Combine(_root, "prefix"),
                FileName = "dotnet",
                Arguments = new[] { FakeEngineDll },
                Before = PlanRunning("--die-now"),
            };
            var result = await EngineInstaller.RunAsync(plan, TimeSpan.FromSeconds(60), CancellationToken.None);
            Assert.False(result.Succeeded);
            Assert.Contains("boom", result.Output);
        }

        [Fact]
        public async Task A_program_that_is_not_there_after_the_first_step_is_reported_by_name()
        {
            var plan = new EngineInstallPlan
            {
                Allowed = true,
                Prefix = Path.Combine(_root, "prefix"),
                ProgramName = "uv",
                ResolveFileName = () => null,
                Before = PlanRunning(),
            };
            var result = await EngineInstaller.RunAsync(plan, TimeSpan.FromSeconds(60), CancellationToken.None);
            Assert.False(result.Succeeded);
            Assert.Contains("uv was not found", result.Output);
        }
    }
}
