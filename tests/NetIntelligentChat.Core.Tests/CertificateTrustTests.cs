using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>
    /// An antivirus (Kaspersky was seen) replaced the certificates of about two of three new connections of Qwen Code to its model server. Node.js, which runs the
    /// program, ignores the Windows certificate store, so it failed with SELF_SIGNED_CERT_IN_CHAIN, but only when all retries of a request were replaced: the
    /// one-message check of the settings passed while a longer conversation failed. The chat now asks Node.js to use the store and says what is wrong.
    /// </summary>
    [Collection("Loc")]
    public class CertificateTrustTests
    {
        private static EngineLaunch Launch(string engineId, ChatSettings settings = null, IDictionary<string, string> host = null)
        {
            using (var dir = new TempDirectory())
            {
                var program = Path.Combine(dir.Path, engineId + ".cmd");
                File.WriteAllText(program, "@echo off");
                return EngineProfiles.Build(new EngineBuildContext
                {
                    Settings = settings ?? new ChatSettings { EngineId = engineId },
                    Paths = new ChatPaths(Path.Combine(dir.Path, "root")),
                    Profile = TestProfiles.Pilotlike(),
                    BridgePath = "C:\\mod\\nic-bridge.exe",
                    HostEnvironment = host ?? new Dictionary<string, string>(),
                    Locate = (id, explicitPath) => program,
                });
            }
        }

        [Theory]
        [InlineData("qwen")]
        [InlineData("gemini")]
        [InlineData("copilot")]
        public void Programs_that_run_on_Node_get_the_system_certificates(string engineId)
        {
            var launch = Launch(engineId);

            Assert.True(launch.NodeBased);
            Assert.Equal("1", launch.Environment[NodeTrust.SystemCaVariable]);
        }

        [Fact]
        public void A_program_that_is_not_an_npm_package_is_left_alone()
        {
            var launch = Launch("cursor");

            Assert.False(launch.NodeBased);
            Assert.False(launch.Environment.ContainsKey(NodeTrust.SystemCaVariable));
        }

        [Fact]
        public void The_users_own_choice_of_the_variable_wins()
        {
            // set for the whole computer: the chat does not touch it
            var inherited = Launch("qwen", host: new Dictionary<string, string> { ["NODE_USE_SYSTEM_CA"] = "0" });
            Assert.False(inherited.Environment.ContainsKey(NodeTrust.SystemCaVariable));

            // set in the environment variables of the program in the settings
            var settings = new ChatSettings { EngineId = "qwen", Environment = new List<EnvVarSetting> { new EnvVarSetting { Name = "NODE_USE_SYSTEM_CA", Value = "0" } } };
            var typed = Launch("qwen", settings);
            Assert.Equal("0", typed.Environment[NodeTrust.SystemCaVariable]);
        }

        [Fact]
        public void The_answer_of_node_is_read_and_only_certificate_failures_are_a_risk()
        {
            var risk = NodeTrust.Parse("{\"v\":\"22.14.0\",\"n\":6,\"f\":4}\n");
            Assert.True(risk.AtRisk);
            Assert.Equal("22.14.0", risk.Version);
            Assert.Equal(6, risk.Attempts);
            Assert.Equal(4, risk.CertificateFailures);
            Assert.False(risk.Known); // too old to list the certificates
            Assert.False(risk.UsesSystemStore);

            Assert.False(NodeTrust.Parse("{\"v\":\"22.21.1\",\"s\":40,\"u\":40,\"n\":6,\"f\":0}").AtRisk);  // all connections passed
            Assert.False(NodeTrust.Parse("{\"v\":\"22.21.1\",\"n\":6,\"f\":0}").AtRisk);                       // no network is not a certificate problem
            Assert.True(NodeTrust.Parse("{\"v\":\"22.21.1\",\"s\":40,\"u\":40,\"n\":6,\"f\":2}").UsesSystemStore);
            Assert.False(NodeTrust.Parse("{\"v\":\"22.21.1\",\"s\":40,\"u\":0,\"n\":6,\"f\":2}").UsesSystemStore);
            Assert.Null(NodeTrust.Parse("not json"));
            Assert.Null(NodeTrust.Parse(""));
            Assert.Null(NodeTrust.Parse(null));
        }

        [Fact]
        public void The_warning_counts_the_failed_connections_and_names_the_way_out_only_when_there_is_a_risk()
        {
            Assert.Equal("", NodeTrust.Warning(null));
            Assert.Equal("", NodeTrust.Warning(new NodeTrustReport { Version = "24.1.0", Attempts = 6, CertificateFailures = 0 }));

            var ignored = NodeTrust.Warning(new NodeTrustReport { Version = "22.14.0", Attempts = 6, CertificateFailures = 4 });
            Assert.Contains("4 of 6 test connections", ignored);
            Assert.Contains("22.14.0", ignored);
            Assert.Contains("22.19", ignored);          // the way out: a newer Node.js
            Assert.Contains("NODE_EXTRA_CA_CERTS", ignored);

            // Node.js looks into the store already: a newer Node.js will not help, the root of the proxy is missing there
            var used = NodeTrust.Warning(new NodeTrustReport { Version = "24.1.0", Known = true, SystemExtra = 40, UsedExtra = 40, Attempts = 6, CertificateFailures = 2 });
            Assert.Contains("2 of 6 test connections", used);
            Assert.Contains("NODE_EXTRA_CA_CERTS", used);
            Assert.DoesNotContain("22.19", used);
        }

        [Fact]
        public void The_test_connections_script_runs_on_a_real_node_and_reports_in_the_expected_shape()
        {
            // Only where node is installed (the machines of the developers and of the CI runners usually have it); a refused network is a report, not a failure.
            var launch = new EngineLaunch { DisplayName = "Fake", FileName = "node", Environment = new Dictionary<string, string>() };
            var report = NodeTrust.Inspect(launch, System.Environment.GetEnvironmentVariable("PATH"), System.TimeSpan.FromSeconds(30));
            if (report == null)
                return;
            Assert.False(string.IsNullOrEmpty(report.Version));
            Assert.Equal(6, report.Attempts);
        }

        [Theory]
        [InlineData("Connection error. (cause: SELF_SIGNED_CERT_IN_CHAIN: self-signed certificate in certificate chain)")]
        [InlineData("request to https://example.test failed, reason: unable to verify the first certificate")]
        [InlineData("UNABLE_TO_VERIFY_LEAF_SIGNATURE")]
        public void Certificate_errors_come_with_the_advice(string error)
        {
            Assert.True(EngineHints.IsCertificateError(error));
            var text = EngineHints.Add("The engine returned an error: " + error, error);
            Assert.Contains("NODE_USE_SYSTEM_CA=1", text);
            Assert.Contains("NODE_EXTRA_CA_CERTS", text);
        }

        [Fact]
        public void Other_errors_get_no_certificate_advice()
        {
            Assert.False(EngineHints.IsCertificateError("Connection error. (cause: ECONNREFUSED)"));
            Assert.DoesNotContain("NODE_USE_SYSTEM_CA", EngineHints.Add("The engine returned an error: 429 rate limit", "429 rate limit"));
        }

        private static EngineLaunch FakeLaunch() => new EngineLaunch
        {
            DisplayName = "Fake",
            FileName = "dotnet",
            Arguments = new[] { Path.Combine(System.AppContext.BaseDirectory, "fake-engine", "NetIntelligentChat.FakeEngine.dll") },
        };

        [Theory]
        [InlineData("certrpc now")]
        [InlineData("certtext now")]
        public async Task A_test_message_that_ends_in_a_certificate_error_is_a_failure_with_the_advice(string message)
        {
            var result = await EngineProbe.RunAsync(FakeLaunch(), Path.GetTempPath(), System.TimeSpan.FromSeconds(30), CancellationToken.None, message);

            Assert.Equal(EngineProbeStatus.Failed, result.Status);
            Assert.Contains("SELF_SIGNED_CERT_IN_CHAIN", result.Message);
            Assert.Contains("NODE_USE_SYSTEM_CA=1", result.Message);
        }
    }
}
