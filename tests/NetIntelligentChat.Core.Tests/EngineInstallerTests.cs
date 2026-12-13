using System;
using System.IO;
using System.Linq;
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
    }
}
