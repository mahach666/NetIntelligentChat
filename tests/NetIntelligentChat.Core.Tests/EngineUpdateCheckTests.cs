using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>The check for a newer version of an agent program: which copy counts, what is installed, what is newest, and what the update does.</summary>
    [Collection("Loc")]
    public class EngineUpdateCheckTests : IDisposable
    {
        private const string Package = "@anthropic-ai/claude-code";

        private readonly string _root = Path.Combine(Path.GetTempPath(), "nic-update-" + Guid.NewGuid().ToString("N"));
        private readonly ChatPaths _paths;
        private readonly CliEngine _claude = CliCatalog.Find(CliCatalog.BuiltIn, "claude-code");

        public EngineUpdateCheckTests()
        {
            Directory.CreateDirectory(_root);
            _paths = new ChatPaths(_root);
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

        // ---- layouts ----

        private string OwnFolder => EngineInstaller.PrefixOf(_paths);
        private string OtherFolder => Path.Combine(_root, "other");

        /// <summary>An npm "global" folder: the shim and node_modules\package\package.json.</summary>
        private static string Install(string folder, string package, string version, string shim = "claude.cmd")
        {
            var packageFolder = Path.Combine(folder, "node_modules", package.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(packageFolder);
            File.WriteAllText(Path.Combine(packageFolder, "package.json"), "{ \"name\": \"" + package + "\", \"version\": \"" + version + "\" }");
            var path = Path.Combine(folder, shim);
            File.WriteAllText(path, "");
            return path;
        }

        private string NodeFolder()
        {
            var folder = Path.Combine(_root, "node");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "npm.cmd"), "");
            return folder;
        }

        private EngineBuildContext Context(string path, bool node = true, bool runners = false) => new EngineBuildContext
        {
            Settings = new ChatSettings { AllowPackageRunners = runners },
            Paths = _paths,
            PathVariable = path,
            ExtraDirectories = node ? new[] { NodeFolder() } : new string[0],
        };

        private sealed class FakeHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _answer;
            public List<HttpRequestMessage> Requests { get; } = new List<HttpRequestMessage>();

            public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) => _answer = answer;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests.Add(request);
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                return _answer(request);
            }
        }

        private static FakeHandler Latest(string version) => Answer("{ \"name\": \"" + Package + "\", \"version\": \"" + version + "\" }");

        private static FakeHandler Answer(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            new FakeHandler(r => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json"), RequestMessage = r });

        private Task<ChatUpdate> Check(EngineBuildContext context, FakeHandler handler, Func<EngineInstallPlan, CancellationToken, Task<EngineInstallResult>> run = null, CliEngine engine = null, CancellationToken cancellation = default) =>
            EngineUpdateCheck.CheckAsync(engine ?? _claude, context, () => new HttpClient(handler), null, cancellation, run ?? NeverRun);

        private static Task<EngineInstallResult> NeverRun(EngineInstallPlan plan, CancellationToken cancellation) => throw new InvalidOperationException("nothing must be started");

        // ---- versions ----

        [Theory]
        [InlineData("2.1.360", "2.1.357", 1)]
        [InlineData("2.1.357", "2.1.357", 0)]
        [InlineData("2.1.357", "2.1.360", -1)]
        [InlineData("2.10.0", "2.9.9", 1)]
        [InlineData("10.0.0", "9.99.99", 1)]
        [InlineData("1.0.0", "1.0.0-beta.1", 1)]
        [InlineData("1.0.0-beta.1", "1.0.0", -1)]
        [InlineData("1.0.0-beta.2", "1.0.0-beta.10", -1)]
        [InlineData("1.0.0-alpha", "1.0.0-beta", -1)]
        [InlineData("1.0.0-1", "1.0.0-alpha", -1)]
        [InlineData("1.0.0-beta", "1.0.0-beta.1", -1)]
        [InlineData("1.0.1-beta", "1.0.0", 1)]
        [InlineData("v2.1.357", "2.1.357", 0)]
        [InlineData("2.1.357.0", "2.1.357", 0)]
        [InlineData("2.1.357+build5", "2.1.357", 0)]
        public void Versions_are_compared_by_semantic_rules(string left, string right, int expected) =>
            Assert.Equal(expected, EngineUpdateCheck.Compare(left, right));

        [Theory]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("latest")]
        [InlineData("2.1")]
        [InlineData("2.1.x")]
        [InlineData("2.1.357.5")]
        [InlineData("1.0.0-")]
        [InlineData("a.b.c")]
        public void A_text_that_is_not_a_version_does_not_compare(string text)
        {
            Assert.Null(EngineUpdateCheck.Compare(text, "1.0.0"));
            Assert.Null(EngineUpdateCheck.Compare("1.0.0", text));
        }

        [Theory]
        [InlineData("@anthropic-ai/claude-code", "@anthropic-ai/claude-code")]
        [InlineData("tool", "tool")]
        [InlineData("@vendor/tool@1.2.3", null)] // pinned: the entry installs exactly this version
        [InlineData("tool@latest", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        [InlineData("../tool", null)]
        [InlineData("Tool", null)]
        public void The_package_name_is_taken_only_when_it_is_a_plain_npm_name(string entry, string expected) =>
            Assert.Equal(expected, EngineUpdateCheck.PackageName(entry));

        // ---- the installed version ----

        [Fact]
        public void The_version_is_read_from_the_package_next_to_the_shim()
        {
            var shim = Install(OwnFolder, Package, "2.1.357");
            Assert.Equal("2.1.357", EngineUpdateCheck.InstalledVersion(shim, Package));
        }

        [Fact]
        public void The_version_of_the_native_program_inside_the_package_is_read_from_that_package()
        {
            Install(OwnFolder, Package, "2.1.357");
            var native = Path.Combine(OwnFolder, "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(native));
            File.WriteAllText(native, "not a program");
            Assert.Equal("2.1.357", EngineUpdateCheck.InstalledVersion(native, Package));
        }

        [Fact]
        public void A_prerelease_is_kept_in_the_version()
        {
            var shim = Install(OwnFolder, Package, "2.2.0-beta.1");
            Assert.Equal("2.2.0-beta.1", EngineUpdateCheck.InstalledVersion(shim, Package));
        }

        [Fact]
        public void Without_a_package_or_a_version_resource_the_version_is_not_known()
        {
            Directory.CreateDirectory(OtherFolder);
            var exe = Path.Combine(OtherFolder, "claude.exe");
            File.WriteAllText(exe, "not a program");
            var shim = Path.Combine(OtherFolder, "claude.cmd");
            File.WriteAllText(shim, "");
            Assert.Null(EngineUpdateCheck.InstalledVersion(exe, Package));
            Assert.Null(EngineUpdateCheck.InstalledVersion(shim, Package));
        }

        [Theory]
        [InlineData("{ \"name\": \"@anthropic-ai/claude-code\" }")]
        [InlineData("{ \"name\": \"@anthropic-ai/claude-code\", \"version\": \"next\" }")]
        [InlineData("{ \"name\": \"@anthropic-ai/claude-code\", \"version\": 2 }")]
        [InlineData("{ \"name\": \"another\", \"version\": \"2.1.357\" }")]
        [InlineData("{ broken")]
        public void A_package_file_that_tells_nothing_is_not_trusted(string json)
        {
            var shim = Install(OwnFolder, Package, "1.0.0");
            File.WriteAllText(Path.Combine(OwnFolder, "node_modules", "@anthropic-ai", "claude-code", "package.json"), json);
            Assert.Null(EngineUpdateCheck.InstalledVersion(shim, Package));
        }

        [Fact]
        public void The_version_resource_of_an_exe_is_used_when_it_looks_like_a_version()
        {
            // the test host is a program with a version resource; whatever it says is either a valid version or not used
            var host = Path.Combine(AppContext.BaseDirectory, "testhost.exe");
            if (!File.Exists(host))
                return;
            var version = EngineUpdateCheck.InstalledVersion(host, Package);
            Assert.True(version == null || EngineUpdateCheck.Compare(version, "0.0.0") != null);
        }

        // ---- nothing to compare ----

        [Fact]
        public async Task A_program_that_is_not_in_the_catalog_has_nothing_to_compare()
        {
            Install(OwnFolder, Package, "2.1.357");
            var stranger = new CliEngine { Id = "stranger", Name = "Stranger", NpxPackage = Package, Executables = new[] { "claude.cmd" } };
            var handler = Latest("2.1.360");
            Assert.Null(await Check(Context(OwnFolder), handler, engine: stranger));
            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task A_program_without_an_npm_package_has_nothing_to_compare()
        {
            Install(OwnFolder, Package, "2.1.357");
            var entry = new CliEngine { Id = "plain", Name = "Plain", Executables = new[] { "claude.cmd" } };
            var context = Context(OwnFolder);
            context.Catalog = new[] { entry };
            var handler = Latest("2.1.360");
            Assert.Null(await Check(context, handler, engine: entry));
            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task A_pinned_package_has_nothing_to_compare()
        {
            Install(OwnFolder, Package, "2.1.357");
            var entry = new CliEngine { Id = "pinned", Name = "Pinned", NpxPackage = Package + "@2.1.357", Executables = new[] { "claude.cmd" } };
            var context = Context(OwnFolder);
            context.Catalog = new[] { entry };
            Assert.Null(await Check(context, Latest("2.1.360"), engine: entry));
        }

        [Fact]
        public async Task A_program_that_is_not_installed_has_nothing_to_compare()
        {
            var handler = Latest("2.1.360");
            Assert.Null(await Check(Context(OwnFolder), handler));
            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task A_program_that_runs_through_npx_has_nothing_to_compare()
        {
            var node = NodeFolder();
            File.WriteAllText(Path.Combine(node, "npx.cmd"), "");
            var handler = Latest("2.1.360");
            Assert.Null(await Check(Context(OwnFolder, runners: true), handler));
            Assert.Empty(handler.Requests);
        }

        // ---- the answer of the registry ----

        [Fact]
        public async Task An_unknown_installed_version_is_a_plain_message_and_the_registry_is_not_asked()
        {
            Install(OwnFolder, Package, "next");
            var handler = Latest("2.1.360");
            var update = await Check(Context(OwnFolder), handler);
            Assert.Contains("Claude", update.Message);
            Assert.Null(update.InstallAsync);
            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task The_registry_is_asked_over_https_for_the_latest_version_without_identifying_headers()
        {
            Install(OwnFolder, Package, "2.1.357");
            var handler = Latest("2.1.357");
            await Check(Context(OwnFolder), handler);

            var request = Assert.Single(handler.Requests);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://registry.npmjs.org/@anthropic-ai/claude-code/latest", request.RequestUri.AbsoluteUri);
            Assert.Empty(request.Headers.UserAgent);
            Assert.Null(request.Headers.Authorization);
            Assert.Equal(new[] { "Accept" }, request.Headers.Select(h => h.Key).ToArray());
        }

        [Fact]
        public async Task The_same_version_is_up_to_date_without_an_action()
        {
            Install(OwnFolder, Package, "2.1.357");
            var update = await Check(Context(OwnFolder), Latest("2.1.357"));
            Assert.Equal("Claude 2.1.357 is up to date.", update.Message);
            Assert.Null(update.InstallAsync);
            Assert.Null(update.Confirmation);
        }

        [Fact]
        public async Task A_newer_installed_version_is_never_replaced_by_an_older_one()
        {
            Install(OwnFolder, Package, "2.2.0");
            var update = await Check(Context(OwnFolder), Latest("2.1.360"));
            Assert.Equal("Claude 2.2.0 is up to date.", update.Message);
            Assert.Null(update.InstallAsync);
        }

        [Fact]
        public async Task An_installed_prerelease_is_older_than_the_same_release()
        {
            Install(OwnFolder, Package, "2.1.360-beta.1");
            var update = await Check(Context(OwnFolder), Latest("2.1.360"));
            Assert.Equal("Claude 2.1.360 is available (installed: 2.1.360-beta.1).", update.Message);
            Assert.NotNull(update.InstallAsync);
        }

        [Fact]
        public async Task An_installed_prerelease_of_a_later_version_is_not_replaced()
        {
            Install(OwnFolder, Package, "2.2.0-beta.1");
            var update = await Check(Context(OwnFolder), Latest("2.1.360"));
            Assert.Null(update.InstallAsync);
        }

        [Theory]
        [InlineData("2.1.361-beta.1")] // a prerelease is not "latest"
        [InlineData("latest")]
        [InlineData("2.1")]
        [InlineData("")]
        [InlineData("2.1.361+build")]
        public async Task A_latest_that_is_not_a_plain_version_is_an_error(string version)
        {
            Install(OwnFolder, Package, "2.1.357");
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Check(Context(OwnFolder), Latest(version)));
            Assert.Contains("Claude", error.Message);
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("[]")]
        [InlineData("{}")]
        [InlineData("{ \"version\": 2 }")]
        [InlineData("{ \"version\": null }")]
        public async Task A_broken_answer_is_an_error(string body)
        {
            Install(OwnFolder, Package, "2.1.357");
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Check(Context(OwnFolder), Answer(body)));
            Assert.StartsWith("Could not check for a newer version of Claude", error.Message);
        }

        [Fact]
        public async Task An_error_status_is_an_error_with_the_status()
        {
            Install(OwnFolder, Package, "2.1.357");
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Check(Context(OwnFolder), Answer("", HttpStatusCode.NotFound)));
            Assert.Contains("404", error.Message);
        }

        [Fact]
        public async Task A_failed_connection_is_an_error_with_a_readable_text()
        {
            Install(OwnFolder, Package, "2.1.357");
            var handler = new FakeHandler(r => throw new HttpRequestException("no route to host"));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Check(Context(OwnFolder), handler));
            Assert.Contains("no route to host", error.Message);
        }

        [Fact]
        public async Task A_too_large_answer_is_an_error()
        {
            Install(OwnFolder, Package, "2.1.357");
            var body = "{ \"version\": \"2.1.360\", \"padding\": \"" + new string('x', 300 * 1024) + "\" }";
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Check(Context(OwnFolder), Answer(body)));
            Assert.Contains("too large", error.Message);
        }

        [Fact]
        public async Task An_answer_that_came_through_an_insecure_redirect_is_an_error()
        {
            Install(OwnFolder, Package, "2.1.357");
            var handler = new FakeHandler(r => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{ \"version\": \"2.1.360\" }"),
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://registry.example/latest"),
            });
            await Assert.ThrowsAsync<InvalidOperationException>(() => Check(Context(OwnFolder), handler));
        }

        [Fact]
        public async Task Cancelling_the_check_is_not_reported_as_a_failure()
        {
            Install(OwnFolder, Package, "2.1.357");
            using (var source = new CancellationTokenSource())
            {
                source.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Check(Context(OwnFolder), Latest("2.1.360"), cancellation: source.Token));
            }
        }

        // ---- the chat's own copy ----

        [Fact]
        public async Task A_newer_version_of_the_own_copy_is_offered_with_the_installer_command()
        {
            Install(OwnFolder, Package, "2.1.357");
            var update = await Check(Context(OwnFolder), Latest("2.1.360"));

            Assert.Equal("Claude 2.1.360 is available (installed: 2.1.357).", update.Message);
            Assert.NotNull(update.InstallAsync);
            Assert.Contains("npm.cmd install -g --prefix", update.Confirmation);
            Assert.Contains(OwnFolder, update.Confirmation);
            Assert.Contains(Package, update.Confirmation);
        }

        [Fact]
        public async Task Installing_the_own_copy_runs_the_installer_plan_and_reports_the_new_version()
        {
            Install(OwnFolder, Package, "2.1.357");
            EngineInstallPlan seen = null;
            var update = await Check(Context(OwnFolder), Latest("2.1.360"), (plan, token) =>
            {
                seen = plan;
                Install(OwnFolder, Package, "2.1.360");
                return Task.FromResult(new EngineInstallResult { Succeeded = true, Output = "" });
            });

            var message = await update.InstallAsync(CancellationToken.None);

            Assert.Equal("Claude was updated to 2.1.360.", message);
            Assert.True(seen.Allowed);
            Assert.Equal(new[] { "install", "-g", "--prefix", OwnFolder, Package, "--no-audit", "--no-fund", "--loglevel=error" }, seen.Arguments);
        }

        [Fact]
        public async Task When_the_installer_is_not_allowed_there_is_no_action_and_the_reason_is_in_the_message()
        {
            Install(OwnFolder, Package, "2.1.357");
            var update = await Check(Context(OwnFolder, node: false), Latest("2.1.360"));

            Assert.Null(update.InstallAsync);
            Assert.Null(update.Confirmation);
            Assert.StartsWith("Claude 2.1.360 is available (installed: 2.1.357).", update.Message);
            Assert.Contains("Node.js", update.Message);
        }

        // ---- another copy ----

        [Fact]
        public async Task Another_copy_of_claude_is_updated_by_its_own_update_command()
        {
            var shim = Install(OtherFolder, Package, "2.1.357");
            var update = await Check(Context(OtherFolder), Latest("2.1.360"));

            Assert.Equal("Claude 2.1.360 is available (installed: 2.1.357).", update.Message);
            Assert.Contains("claude.cmd update", update.Confirmation);
            Assert.Contains(OtherFolder, update.Confirmation);

            EngineInstallPlan seen = null;
            update = await Check(Context(OtherFolder), Latest("2.1.360"), (plan, token) =>
            {
                seen = plan;
                Install(OtherFolder, Package, "2.1.360");
                return Task.FromResult(new EngineInstallResult { Succeeded = true, Output = "Updated" });
            });
            Assert.Equal("Claude was updated to 2.1.360.", await update.InstallAsync(CancellationToken.None));
            Assert.Equal(shim, seen.FileName);
            Assert.Equal(new[] { "update" }, seen.Arguments);
            Assert.True(seen.Allowed);
            Assert.StartsWith(Path.Combine(_root, "engines"), seen.Prefix);
        }

        [Fact]
        public async Task Another_copy_of_another_program_gets_no_action()
        {
            Install(OtherFolder, "@vendor/tool", "1.0.0", "tool.cmd");
            var entry = new CliEngine { Id = "tool", Name = "Tool", NpxPackage = "@vendor/tool", Executables = new[] { "tool.cmd" } };
            var context = Context(OtherFolder);
            context.Catalog = new[] { entry };
            var handler = Answer("{ \"version\": \"1.1.0\" }");

            var update = await Check(context, handler, engine: entry);

            Assert.Equal("https://registry.npmjs.org/@vendor/tool/latest", handler.Requests.Single().RequestUri.AbsoluteUri);
            Assert.Null(update.InstallAsync);
            Assert.StartsWith("Tool 1.1.0 is available (installed: 1.0.0).", update.Message);
            Assert.Contains("update it the way you installed it", update.Message);
        }

        // ---- after the action ----

        [Fact]
        public async Task A_failed_action_throws_with_the_output_and_the_advice_to_close_other_windows()
        {
            Install(OwnFolder, Package, "2.1.357");
            var update = await Check(Context(OwnFolder), Latest("2.1.360"),
                (plan, token) => Task.FromResult(new EngineInstallResult { Succeeded = false, Output = "npm ERR! EBUSY: resource busy or locked" }));

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => update.InstallAsync(CancellationToken.None));

            Assert.Contains("EBUSY", error.Message);
            Assert.Contains("Close other windows", error.Message);
        }

        [Fact]
        public async Task A_program_that_cannot_be_started_throws_with_a_readable_text()
        {
            Install(OtherFolder, Package, "2.1.357");
            var update = await Check(Context(OtherFolder), Latest("2.1.360"),
                (plan, token) => throw new System.ComponentModel.Win32Exception("The system cannot find the file specified"));

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => update.InstallAsync(CancellationToken.None));

            Assert.Contains("cannot find the file", error.Message);
            Assert.Contains("Close other windows", error.Message);
        }

        [Fact]
        public async Task Cancelling_the_action_is_not_reported_as_a_failure()
        {
            Install(OwnFolder, Package, "2.1.357");
            var update = await Check(Context(OwnFolder), Latest("2.1.360"), (plan, token) => throw new OperationCanceledException());
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => update.InstallAsync(CancellationToken.None));
        }

        [Fact]
        public async Task An_action_that_leaves_the_version_alone_says_so_with_the_last_lines_of_output()
        {
            Install(OwnFolder, Package, "2.1.357");
            var output = string.Join("\n", Enumerable.Range(1, 10).Select(i => "line " + i));
            var update = await Check(Context(OwnFolder), Latest("2.1.360"),
                (plan, token) => Task.FromResult(new EngineInstallResult { Succeeded = true, Output = output }));

            var message = await update.InstallAsync(CancellationToken.None);

            Assert.StartsWith("Claude is still at version 2.1.357 after the update.", message);
            Assert.Contains("Close other windows", message);
            Assert.Contains("line 10", message);
            Assert.DoesNotContain("line 1\n", message);
        }

        [Fact]
        public async Task A_version_that_cannot_be_read_after_the_action_is_said_so()
        {
            Install(OwnFolder, Package, "2.1.357");
            var update = await Check(Context(OwnFolder), Latest("2.1.360"), (plan, token) =>
            {
                File.Delete(Path.Combine(OwnFolder, "node_modules", "@anthropic-ai", "claude-code", "package.json"));
                return Task.FromResult(new EngineInstallResult { Succeeded = true, Output = "" });
            });

            Assert.Equal("Claude was updated, but its new version could not be read.", await update.InstallAsync(CancellationToken.None));
        }
    }
}
