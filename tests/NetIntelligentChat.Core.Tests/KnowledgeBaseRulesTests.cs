using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>
    /// A connected knowledge base comes first: the standing guidance goes into the prompt, and the rules the server hands out
    /// (<c>get_rules</c>) go in as binding text. Servers that are not marked as a knowledge base are left alone.
    /// </summary>
    [Collection("Loc")]
    public class KnowledgeBaseRulesTests
    {
        private sealed class Transport : IMcpTransport
        {
            private readonly Func<string, JToken, JToken> _handler;

            public Transport(Func<string, JToken, JToken> handler) => _handler = handler;

            public string ProtocolVersion { get; set; }
            public Task<JToken> RequestAsync(string method, JToken parameters, CancellationToken cancellation) => Task.FromResult(_handler(method, parameters));
            public Task NotifyAsync(string method, JToken parameters, CancellationToken cancellation) => Task.CompletedTask;
            public string Diagnostics() => "";
            public void Dispose()
            {
            }
        }

        private sealed class Scenario
        {
            public bool Flagged = true;
            public bool RulesTool = true;
            public string RulesAnswer = "## Remarks\nNever use yellow for remarks.";
            public bool RulesError;
            public readonly List<JToken> RulesCalls = new List<JToken>();
            public readonly List<string> Notices = new List<string>();

            public McpExtensions Create()
            {
                Func<McpServerSetting, IMcpTransport> transports = s => new Transport((method, p) =>
                {
                    switch (method)
                    {
                        case "initialize":
                            return new JObject { ["protocolVersion"] = "2025-06-18", ["serverInfo"] = new JObject { ["name"] = "EzRag" } };
                        case "tools/list":
                            var tools = new JArray(new JObject { ["name"] = "search" });
                            if (RulesTool)
                                tools.Add(new JObject { ["name"] = "get_rules" });
                            return new JObject { ["tools"] = tools };
                        case "tools/call":
                            RulesCalls.Add(p["arguments"]);
                            return new JObject
                            {
                                ["isError"] = RulesError,
                                ["content"] = new JArray(new JObject { ["type"] = "text", ["text"] = RulesError ? "boom" : RulesAnswer }),
                            };
                        default:
                            return new JObject();
                    }
                });
                var server = new McpServerSetting { Name = "ezrag", Url = "https://rag.test/mcp", KnowledgeBase = Flagged };
                return new McpExtensions(new[] { server }, false, transports, new FakeConfirmations(), Notices.Add);
            }
        }

        [Fact]
        public async Task A_knowledge_base_gets_the_standing_guidance_and_its_rules_as_binding()
        {
            var scenario = new Scenario();
            var extensions = scenario.Create();

            await extensions.InitializeAsync(CancellationToken.None);
            var prompt = extensions.PromptNotes();

            Assert.Contains("A knowledge base is connected: “ezrag” (its tools are named ezrag_<tool>)", prompt);
            Assert.Contains("primary source", prompt);
            Assert.Contains("takes priority over your general knowledge", prompt);
            Assert.Contains("do not carry the request out silently", prompt);
            Assert.Contains("They are binding", prompt);
            Assert.Contains("Never use yellow for remarks.", prompt);
            Assert.True(prompt.IndexOf("A knowledge base is connected", StringComparison.Ordinal) < prompt.IndexOf("<<<RULES", StringComparison.Ordinal));
            var call = Assert.Single(scenario.RulesCalls);
            Assert.Equal(McpExtensions.MaxRulesChars, (int)call["max_chars"]);
            Assert.Empty(scenario.Notices);
        }

        [Theory]
        [InlineData("No rules are set.")]
        [InlineData("  no rules are set.\n")]
        public async Task A_server_without_rules_gives_the_guidance_only(string answer)
        {
            var scenario = new Scenario { RulesAnswer = answer };
            var extensions = scenario.Create();

            await extensions.InitializeAsync(CancellationToken.None);
            var prompt = extensions.PromptNotes();

            Assert.Contains("A knowledge base is connected", prompt);
            Assert.DoesNotContain("<<<RULES", prompt);
            Assert.DoesNotContain("They are binding", prompt);
        }

        [Fact]
        public async Task A_server_without_the_rules_tool_is_not_asked_for_rules()
        {
            var scenario = new Scenario { RulesTool = false };
            var extensions = scenario.Create();

            await extensions.InitializeAsync(CancellationToken.None);

            Assert.Empty(scenario.RulesCalls);
            Assert.Contains("A knowledge base is connected", extensions.PromptNotes());
        }

        [Fact]
        public async Task A_server_that_is_not_marked_as_a_knowledge_base_is_not_asked_and_gets_no_guidance()
        {
            var scenario = new Scenario { Flagged = false };
            var extensions = scenario.Create();

            await extensions.InitializeAsync(CancellationToken.None);

            Assert.Empty(scenario.RulesCalls);
            Assert.Null(extensions.PromptNotes());
        }

        [Fact]
        public async Task Rules_that_fail_to_load_are_reported_and_the_server_still_works()
        {
            var scenario = new Scenario { RulesError = true };
            var extensions = scenario.Create();

            await extensions.InitializeAsync(CancellationToken.None);

            var notice = Assert.Single(scenario.Notices);
            Assert.Contains("rules of the knowledge base “ezrag” could not be loaded", notice);
            Assert.Contains("boom", notice);
            Assert.Contains("A knowledge base is connected", extensions.PromptNotes());
            Assert.Contains(extensions.ListTools(), t => t.Name == "ezrag_search");
        }

        [Fact]
        public async Task Rules_are_clipped_to_the_prompt_budget()
        {
            var scenario = new Scenario { RulesAnswer = new string('r', McpExtensions.MaxRulesChars + 5000) };
            var extensions = scenario.Create();

            await extensions.InitializeAsync(CancellationToken.None);
            var prompt = extensions.PromptNotes();

            Assert.Contains(new string('r', McpExtensions.MaxRulesChars) + "…", prompt);
            Assert.DoesNotContain(new string('r', McpExtensions.MaxRulesChars + 1), prompt);
        }

        [Fact]
        public void The_setup_marks_the_server_as_a_knowledge_base_and_the_mark_is_saved()
        {
            KnowledgeBaseSetup.TryNormalizeAddress("localhost:8765", out var address, out _, out _);
            var server = KnowledgeBaseSetup.Create(address, "key");
            Assert.True(server.KnowledgeBase);

            var path = Path.Combine(Path.GetTempPath(), "nic-kb-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var store = new ChatSettingsStore(path, new PlainSecretProtector());
                var settings = new ChatSettings();
                settings.McpServers.Add(server);
                settings.McpServers.Add(new McpServerSetting { Name = "other", Url = "https://x.test/mcp" });
                store.Save(settings);

                var loaded = new ChatSettingsStore(path, new PlainSecretProtector()).Load();

                Assert.True(loaded.McpServers.Single(s => s.Name == "ezrag").KnowledgeBase);
                Assert.False(loaded.McpServers.Single(s => s.Name == "other").KnowledgeBase);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
