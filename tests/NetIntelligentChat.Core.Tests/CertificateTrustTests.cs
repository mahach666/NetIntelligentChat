using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        public void The_host_names_of_the_test_are_checked_and_default_to_the_registry()
        {
            Assert.True(NodeTrust.IsHostName("api.qwen.ai"));
            Assert.True(NodeTrust.IsHostName("localhost"));
            Assert.False(NodeTrust.IsHostName(""));
            Assert.False(NodeTrust.IsHostName("a b"));
            Assert.False(NodeTrust.IsHostName("x'];process.exit();//"));
            Assert.False(NodeTrust.IsHostName("a..b"));
            Assert.False(NodeTrust.IsHostName("-a.example"));

            Assert.Equal(new[] { NodeTrust.TestHost }, NodeTrust.HostsFor(new EngineLaunch()));
            Assert.Equal(new[] { "api.qwen.ai", "chat.qwen.ai" }, NodeTrust.HostsFor(new EngineLaunch { Hosts = new[] { "api.qwen.ai", "bad host", "chat.qwen.ai", "API.qwen.ai" } }));
            Assert.Equal(4, NodeTrust.HostsFor(new EngineLaunch { Hosts = new[] { "a.test", "b.test", "c.test", "d.test", "e.test" } }).Count);
        }

        [Fact]
        public void The_catalog_names_the_service_of_the_program_not_only_the_registry()
        {
            // Kaspersky replaced the certificates of api.qwen.ai (about 21 of 30 connections) and left registry.npmjs.org alone (0 of 30): a test of the registry
            // said "all well" while Qwen Code failed.
            var qwen = CliCatalog.BuiltIn.Single(e => e.Id == "qwen");
            Assert.Contains("api.qwen.ai", qwen.Hosts);
            Assert.DoesNotContain(NodeTrust.TestHost, qwen.Hosts);
            Assert.All(CliCatalog.BuiltIn.SelectMany(e => e.Hosts), host => Assert.True(NodeTrust.IsHostName(host), host));
            Assert.Contains("api.qwen.ai", Launch("qwen").Hosts);
        }

        [Fact]
        public void A_users_catalog_entry_may_name_its_hosts_and_a_bad_name_is_refused()
        {
            using (var dir = new TempDirectory())
            {
                var file = Path.Combine(dir.Path, "engines.json");
                File.WriteAllText(file, "{ \"engines\": [ { \"id\": \"mine\", \"npx\": \"my-agent\", \"hosts\": [\"api.example.test\"] }, { \"id\": \"bad\", \"npx\": \"bad-agent\", \"hosts\": [\"x'];//\"] } ] }");
                var engines = CliCatalog.Load(file, out var problems);
                Assert.Equal(new[] { "api.example.test" }, engines.Single(e => e.Id == "mine").Hosts);
                Assert.DoesNotContain(engines, e => e.Id == "bad");
                Assert.Contains(problems, p => p.Contains("host"));
            }
        }

        [Theory]
        [InlineData("24.22.3", true)]
        [InlineData("24.0.0", true)]
        [InlineData("22.19.0", true)]
        [InlineData("22.23.5", true)]
        [InlineData("22.18.9", false)]
        [InlineData("22.14.0", false)]
        [InlineData("20.11.1", false)]
        [InlineData("", false)]
        public void Only_a_node_that_obeys_the_variable_is_told_to_set_it(string version, bool supported)
        {
            Assert.Equal(supported, new NodeTrustReport { Version = version }.SupportsVariable);
        }

        [Theory]
        [InlineData("0", true)]
        [InlineData("", true)]
        [InlineData("false", true)]
        [InlineData("1", false)]
        [InlineData(null, false)]   // not known: no claim
        public void The_variable_counts_as_off_unless_it_is_1(string value, bool off)
        {
            Assert.Equal(off, new NodeTrustReport { Version = "24.22.3", SystemCaValue = value }.VariableOff);
        }

        [Fact]
        public void A_node_that_could_use_the_store_but_is_told_not_to_gets_the_advice_to_switch_it_on_not_to_update_node()
        {
            // seen on the test PC: Node.js 24.22.3 with NODE_USE_SYSTEM_CA=0 set by the user; the advice to update Node.js to 22.19 was wrong there
            var report = NodeTrust.Parse("{\"v\":\"24.22.3\",\"e\":\"0\",\"s\":40,\"u\":0,\"n\":12,\"f\":8,\"h\":{\"api.qwen.ai\":{\"n\":6,\"f\":4},\"chat.qwen.ai\":{\"n\":6,\"f\":4}}}");
            Assert.Equal("0", report.SystemCaValue);
            var warning = NodeTrust.Warning(report);
            Assert.Contains("8 of 12 test connections to api.qwen.ai, chat.qwen.ai", warning);
            Assert.Contains("NODE_USE_SYSTEM_CA to 1", warning);
            Assert.DoesNotContain("22.19", warning);
            Assert.DoesNotContain("NODE_EXTRA_CA_CERTS", warning);

            // switched on and still failing: the root of the proxy is not in the store
            var on = NodeTrust.Warning(NodeTrust.Parse("{\"v\":\"24.22.3\",\"e\":\"1\",\"s\":40,\"u\":40,\"n\":6,\"f\":2}"));
            Assert.Contains("NODE_EXTRA_CA_CERTS", on);
            Assert.DoesNotContain("NODE_USE_SYSTEM_CA to 1", on);

            // an old Node.js ignores the variable: update it
            var old = NodeTrust.Warning(NodeTrust.Parse("{\"v\":\"22.14.0\",\"e\":\"1\",\"n\":6,\"f\":2}"));
            Assert.Contains("22.19", old);
        }

        [Fact]
        public void An_address_the_user_gave_the_program_is_tested_first()
        {
            var launch = new EngineLaunch
            {
                Hosts = new[] { "api.qwen.ai", "chat.qwen.ai" },
                Environment = new Dictionary<string, string>
                {
                    ["OPENAI_BASE_URL"] = "https://api.deepseek.com/v1",
                    ["OPENAI_API_KEY"] = "https://not-an-address-variable.test",
                    ["PLAIN_HTTP_BASE_URL"] = "http://insecure.test",
                    ["BROKEN_ENDPOINT"] = "x'];process.exit();//",
                },
            };
            Assert.Equal(new[] { "api.deepseek.com", "api.qwen.ai", "chat.qwen.ai" }, NodeTrust.HostsFor(launch));
        }

        [Fact]
        public void The_parsed_answer_names_the_failed_hosts_and_the_warning_shows_them()
        {
            var report = NodeTrust.Parse("{\"v\":\"22.14.0\",\"n\":12,\"f\":3,\"h\":{\"registry.npmjs.org\":{\"n\":6,\"f\":0},\"api.qwen.ai\":{\"n\":6,\"f\":3}}}");
            Assert.Equal(new[] { "api.qwen.ai" }, report.FailedHosts);
            var warning = NodeTrust.Warning(report);
            Assert.Contains("3 of 12 test connections to api.qwen.ai", warning);
            Assert.DoesNotContain("registry.npmjs.org", warning);
        }

        private static string RunNode(string script)
        {
            var node = EngineLocator.FindByNames(new[] { "node.exe", "node" }, null, System.Environment.GetEnvironmentVariable("PATH"), null);
            if (node == null)
                return null;
            var info = new System.Diagnostics.ProcessStartInfo
            {
                FileName = node,
                Arguments = ArgumentQuoting.Join(new[] { "-e", script }),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            using (var process = System.Diagnostics.Process.Start(info))
            {
                process.StandardInput.Close();
                var output = process.StandardOutput.ReadToEndAsync();
                process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30000))
                {
                    process.Kill();
                    return null;
                }
                return output.GetAwaiter().GetResult();
            }
        }

        [Fact]
        public void The_script_on_a_real_node_counts_refused_connections_as_nothing_and_a_replaced_certificate_as_a_failure()
        {
            // Only where node is installed (the machines of the developers and of the CI runners usually have it).
            var free = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            free.Start();
            var closedPort = ((System.Net.IPEndPoint)free.LocalEndpoint).Port;
            free.Stop();
            var refused = RunNode(NodeTrust.Script(new[] { "localhost" }, closedPort));
            if (refused == null)
                return;
            var none = NodeTrust.Parse(refused);
            Assert.False(string.IsNullOrEmpty(none.Version));
            Assert.NotNull(none.SystemCaValue);   // the script reports what the variable is in the program's environment (empty: not set)
            Assert.Equal(0, none.Attempts);       // nobody answered: that says nothing about certificates
            Assert.False(none.AtRisk);

            // A server with a self-signed certificate: every handshake is refused by the certificate check, for this host only.
            using (var rsa = System.Security.Cryptography.RSA.Create(2048))
            {
                var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=localhost", rsa, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
                using (var generated = request.CreateSelfSigned(System.DateTimeOffset.UtcNow.AddDays(-1), System.DateTimeOffset.UtcNow.AddDays(1)))
                using (var certificate = new System.Security.Cryptography.X509Certificates.X509Certificate2(generated.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx)))
                {
                    var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                    listener.Start();
                    var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                    var stop = false;
                    var accepting = Task.Run(async () =>
                    {
                        while (!stop)
                        {
                            try
                            {
                                var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                                var ignored = Task.Run(() =>
                                {
                                    try
                                    {
                                        using (client)
                                        using (var ssl = new System.Net.Security.SslStream(client.GetStream(), false))
                                            ssl.AuthenticateAsServer(certificate);
                                    }
                                    catch (System.Exception)
                                    {
                                    }
                                });
                            }
                            catch (System.Exception)
                            {
                                return;
                            }
                        }
                    });
                    try
                    {
                        var output = RunNode(NodeTrust.Script(new[] { "localhost" }, port));
                        var report = NodeTrust.Parse(output);
                        Assert.Equal(6, report.Attempts);
                        Assert.Equal(6, report.CertificateFailures);
                        Assert.True(report.AtRisk);
                        Assert.Equal(new[] { "localhost" }, report.FailedHosts);
                    }
                    finally
                    {
                        stop = true;
                        listener.Stop();
                    }
                }
            }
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
