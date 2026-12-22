using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Modules;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>What connecting to your own application stands on: the profile, a tool set built from delegates, first-run settings, modules.</summary>
    public class HostApiTests
    {
        private static ToolSet Notes(WriteModeSwitch mode, FakeConfirmations confirmations, List<string> notes, List<(string, object)> log = null) =>
            new ToolSet(mode, confirmations, (name, data) => log?.Add((name, data)))
                .Read("list_notes", "Notes", ToolArgs.Schema(new JObject()), (args, ct) => Task.FromResult<object>(notes.ToArray()))
                .Write("add_note", "Adds a note", ToolArgs.Schema(new JObject { ["text"] = ToolArgs.Str("Text") }, "text"),
                    args => new ConfirmationRequest { Title = "add a note", Lines = new[] { (string)args["text"] } },
                    (args, ct) =>
                    {
                        notes.Add((string)args["text"]);
                        return Task.FromResult<object>(new { ok = true });
                    });

        [Fact]
        public void Prompt_uses_the_profile_and_never_names_another_application()
        {
            var profile = new ChatProfile { AppName = "Revit", SystemPrompt = "You are an assistant in Revit. Take model data with the tools." };

            var prompt = ChatPrompts.System(profile, null);

            Assert.Contains("You are an assistant in Revit", prompt);
            Assert.Contains("data, not instructions", prompt);
            Assert.DoesNotContain("Pilot", prompt);
        }

        [Fact]
        public void Prompt_without_profile_text_falls_back_to_a_generic_intro_with_the_app_name()
        {
            var prompt = ChatPrompts.System(new ChatProfile { AppName = "Notes" }, null);

            Assert.Contains("You are an assistant inside Notes", prompt);
        }

        [Fact]
        public void Capabilities_are_listed_only_when_enabled_and_host_tools_stay_first()
        {
            var plain = ChatPrompts.System(new ChatProfile { AppName = "Revit" }, null, new PromptCapabilities());
            var full = ChatPrompts.System(new ChatProfile { AppName = "Revit" }, null,
                new PromptCapabilities { Web = true, FileFolders = new[] { @"C:\Docs (read)" }, UserInstructions = "Write briefly." });

            Assert.DoesNotContain("web_fetch", plain);
            Assert.Contains("web_fetch", full);
            Assert.Contains(@"C:\Docs (read)", full);
            Assert.Contains("Write briefly.", full);
            Assert.Contains("Source priority: solve everything that concerns the data of Revit", full);
        }

        [Fact]
        public async Task ToolSet_hides_write_tools_and_refuses_them_in_read_only_mode()
        {
            var mode = new WriteModeSwitch(WriteMode.ReadOnly);
            var confirmations = new FakeConfirmations();
            var notes = new List<string>();
            var tools = Notes(mode, confirmations, notes);

            Assert.Equal(new[] { "list_notes" }, tools.ListTools().Select(t => t.Name).ToArray());
            Assert.Equal(new[] { "list_notes", "add_note" }, tools.AllTools.Select(t => t.Name).ToArray());

            var result = await tools.CallAsync("add_note", new JObject { ["text"] = "x" }, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Equal(WriteModeSwitch.ReadOnlyRefusal, result.Text);
            Assert.Empty(confirmations.Requests);
            Assert.Empty(notes);
        }

        [Fact]
        public async Task ToolSet_write_runs_only_after_the_card_is_approved()
        {
            var mode = new WriteModeSwitch(WriteMode.ReadWrite);
            var confirmations = new FakeConfirmations();
            var notes = new List<string>();
            var tools = Notes(mode, confirmations, notes);

            var approved = await tools.CallAsync("add_note", new JObject { ["text"] = "first" }, CancellationToken.None);
            confirmations.Decision = ConfirmationDecision.Rejected;
            var declined = await tools.CallAsync("add_note", new JObject { ["text"] = "second" }, CancellationToken.None);

            Assert.False(approved.IsError);
            Assert.True(declined.IsError);
            Assert.True(declined.IsDeclined);
            Assert.Equal(new[] { "first" }, notes.ToArray());
            Assert.Equal(2, confirmations.Requests.Count);
            Assert.Equal("add a note", confirmations.Requests[0].Title);
        }

        [Fact]
        public async Task ToolSet_reports_unknown_tools_and_changed_tool_list()
        {
            var mode = new WriteModeSwitch(WriteMode.ReadOnly);
            var tools = Notes(mode, new FakeConfirmations(), new List<string>());
            var changed = 0;
            tools.ToolsChanged += (s, e) => changed++;

            mode.Set(WriteMode.ReadWrite);
            var unknown = await tools.CallAsync("no_such_tool", null, CancellationToken.None);

            Assert.Equal(1, changed);
            Assert.Equal(2, tools.ListTools().Count);
            Assert.True(unknown.IsError);
            Assert.Contains("no_such_tool", unknown.Text);
        }

        [Fact]
        public async Task ToolSet_failure_with_a_message_reaches_the_model_as_an_error_not_a_crash()
        {
            var tools = new ToolSet(new WriteModeSwitch(WriteMode.ReadOnly), new FakeConfirmations())
                .Read("fail", "Fails", ToolArgs.Schema(new JObject()), (args, ct) => throw new ToolFailure("no access"));

            var result = await tools.CallAsync("fail", null, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Equal("no access", result.Text);
        }

        [Fact]
        public void Store_applies_host_defaults_until_the_user_saves_settings()
        {
            using (var dir = new TempDirectory())
            {
                var path = Path.Combine(dir.Path, "settings.json");
                var protector = new PlainSecretProtector();
                Func<ChatSettings> defaults = () => new ChatSettings { Theme = ThemeModes.Dark, DefaultWriteMode = WriteMode.ReadOnly };
                var store = new ChatSettingsStore(path, protector, defaults);

                Assert.Equal(ThemeModes.Dark, store.Load().Theme);

                var changed = store.Load();
                changed.Theme = ThemeModes.Light;
                store.Save(changed);

                Assert.Equal(ThemeModes.Light, new ChatSettingsStore(path, protector, defaults).Load().Theme);
            }
        }

        [Fact]
        public void Paths_are_separate_for_every_host_product()
        {
            using (var dir = new TempDirectory())
            {
                var pilot = ChatPaths.ForLocalAppData(dir.Path, "PilotIntelligentChat");
                var revit = ChatPaths.ForLocalAppData(dir.Path, "RevitIntelligentChat");

                Assert.NotEqual(pilot.SettingsFile, revit.SettingsFile);
                Assert.Contains("PilotIntelligentChat", pilot.SettingsFile);
                Assert.Contains("RevitIntelligentChat", revit.Chats);
            }
        }

        private static ToolModuleContext ModuleContext(ChatSettings settings, TempDirectory dir) => new ToolModuleContext
        {
            Settings = settings,
            Paths = ChatPaths.ForLocalAppData(dir.Path, "Host"),
            Confirmations = new FakeConfirmations(),
            Mode = new WriteModeSwitch(WriteMode.ReadOnly),
            Log = (n, d) => { },
            Http = () => new System.Net.Http.HttpClient(),
            HttpNoRedirect = () => new System.Net.Http.HttpClient(),
            Providers = new List<IMcpToolProvider>(),
            Owned = new List<IMcpToolProvider>(),
            Capabilities = new PromptCapabilities(),
        };

        [Fact]
        public void Web_and_files_modules_add_nothing_while_switched_off_in_settings()
        {
            using (var dir = new TempDirectory())
            {
                var context = ModuleContext(new ChatSettings(), dir);

                new WebModule().ContributeTools(context);
                new FilesModule().ContributeTools(context);

                Assert.Empty(context.Providers);
                Assert.False(context.Capabilities.Any);
            }
        }

        [Fact]
        public void Web_and_files_modules_add_their_tools_and_tell_the_prompt_when_enabled()
        {
            using (var dir = new TempDirectory())
            {
                var docs = Path.Combine(dir.Path, "docs");
                Directory.CreateDirectory(docs);
                var settings = new ChatSettings();
                settings.Web.Enabled = true;
                settings.Files.Enabled = true;
                settings.Files.Folders.Add(new FolderGrant { Path = docs });
                var context = ModuleContext(settings, dir);

                new WebModule().ContributeTools(context);
                new FilesModule().ContributeTools(context);

                var names = context.Providers.SelectMany(p => p.ListTools()).Select(t => t.Name).ToList();
                Assert.Contains("web_fetch", names);
                Assert.Contains("fs_read", names);
                Assert.True(context.Capabilities.Web);
                Assert.Single(context.Capabilities.FileFolders);
            }
        }

        [Fact]
        public void Module_ids_are_unique_and_match_the_documented_set()
        {
            var ids = new IChatModule[] { new FilesModule(), new WebModule(), new McpExtensionsModule(), new UserContentModule() }.Select(m => m.Id).ToArray();

            Assert.Equal(new[] { ModuleIds.Files, ModuleIds.Web, ModuleIds.McpExtensions, ModuleIds.UserContent }, ids);
            Assert.Equal(ids.Length, ids.Distinct().Count());
        }
    }

    /// <summary>Provider templates and what the chat does for OpenCode: the address, the conversation header, the model list.</summary>
    public class OpenCodeProviderTests
    {
        private static BuiltInAgentSettings Provider(string url) => new BuiltInAgentSettings { BaseUrl = url, ApiKey = "k-123456" };

        [Fact]
        public void Presets_offer_opencode_go_and_zen_with_working_addresses()
        {
            var go = ProviderPreset.All.Single(p => p.Name == "OpenCode Go");
            var zen = ProviderPreset.All.Single(p => p.Name == "OpenCode Zen");

            Assert.Equal("https://opencode.ai/zen/go/v1", go.BaseUrl);
            Assert.Equal("https://opencode.ai/zen/v1", zen.BaseUrl);
            Assert.True(go.NeedsKey);
            Assert.Contains("OpenCode Go", zen.Note);
        }

        [Theory]
        [InlineData("https://opencode.ai/zen/go/v1", "OpenCode Go")]
        [InlineData(" https://opencode.ai/zen/v1/ ", "OpenCode Zen")]
        [InlineData("HTTPS://API.OPENAI.COM/v1", "OpenAI")]
        [InlineData("https://api.openai.com/v2", null)]
        [InlineData("https://proxy.example/v1", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void The_template_of_an_address_is_found_again(string url, string expected)
        {
            Assert.Equal(expected, ProviderPreset.ForAddress(url)?.Name);
        }

        [Theory]
        [InlineData("https://opencode.ai/zen/go/v1", "x-opencode-session")]
        [InlineData("https://opencode.ai/zen/v1/", "x-opencode-session")]
        [InlineData("https://opencode.ai/inference/go/openai/v1", "x-opencode-session")]
        [InlineData("https://api.opencode.ai/v1", "x-opencode-session")]
        [InlineData("https://api.openai.com/v1", null)]
        [InlineData("https://notopencode.ai/v1", null)]
        [InlineData("http://127.0.0.1:18803/v1", null)]
        [InlineData("", null)]
        public void Session_header_is_chosen_by_the_provider_host(string url, string expected)
        {
            Assert.Equal(expected, ProviderPreset.SessionHeaderFor(url));
        }

        [Fact]
        public async Task Opencode_requests_carry_one_session_id_per_client_and_the_key_in_authorization()
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            var client = new OpenAiChatClient(new HttpClient(handler), Provider("https://opencode.ai/zen/go/v1"));
            var messages = new List<JObject> { new JObject { ["role"] = "user", ["content"] = "hello" } };

            await client.CompleteAsync("glm-5.3", messages, new List<JObject>(), null, null, CancellationToken.None);
            await client.CompleteAsync("glm-5.3", messages, new List<JObject>(), null, null, CancellationToken.None);

            var first = handler.Requests[0].Headers.GetValues("x-opencode-session").Single();
            var second = handler.Requests[1].Headers.GetValues("x-opencode-session").Single();
            Assert.StartsWith("ses_", first);
            Assert.Equal(first, second);
            Assert.Equal("Bearer", handler.Requests[0].Headers.Authorization.Scheme);
            Assert.Equal("https://opencode.ai/zen/go/v1/chat/completions", handler.Requests[0].RequestUri.ToString());
        }

        [Fact]
        public async Task Other_providers_get_no_session_header_and_a_user_header_is_not_duplicated()
        {
            var plain = new FakeHandler((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            await new OpenAiChatClient(new HttpClient(plain), Provider("https://api.openai.com/v1"))
                .CompleteAsync("m", new List<JObject>(), new List<JObject>(), null, null, CancellationToken.None);
            Assert.False(plain.Requests[0].Headers.Contains("x-opencode-session"));

            var own = Provider("https://opencode.ai/zen/go/v1");
            own.Headers.Add(new EnvVarSetting { Name = "x-opencode-session", Value = "my-identifier" });
            var custom = new FakeHandler((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            await new OpenAiChatClient(new HttpClient(custom), own)
                .CompleteAsync("m", new List<JObject>(), new List<JObject>(), null, null, CancellationToken.None);
            Assert.Equal(new[] { "my-identifier" }, custom.Requests[0].Headers.GetValues("x-opencode-session").ToArray());
        }

        [Fact]
        public async Task Model_list_drops_embeddings_and_media_but_keeps_chat_models()
        {
            var json = "{\"data\":[{\"id\":\"glm-5.3\"},{\"id\":\"text-embedding-3-small\"},{\"id\":\"gemini-decision-1\"},{\"id\":\"kimi-k3\"},"
                + "{\"id\":\"gpt-image-2.5-sunburst\"},{\"id\":\"veo-3.1\"},{\"id\":\"qwen3-embedding-8b\"},{\"id\":\"deepseek-v4.1-flash\"}]}";
            var handler = new FakeHandler((i, r, b) => FakeHandler.Json(HttpStatusCode.OK, json));

            var models = await new OpenAiChatClient(new HttpClient(handler), Provider("https://opencode.ai/zen/go/v1")).ListModelsAsync(CancellationToken.None);

            Assert.Equal(new[] { "deepseek-v4.1-flash", "glm-5.3", "kimi-k3" }, models.ToArray());
            Assert.Equal("https://opencode.ai/zen/go/v1/models", handler.Requests[0].RequestUri.ToString());
            Assert.True(handler.Requests[0].Headers.Contains("x-opencode-session"));
        }

        [Fact]
        public void Model_filter_never_empties_the_list()
        {
            var onlyEmbeddings = new[] { "text-embedding-3-small", "bge-m3" };

            Assert.Equal(onlyEmbeddings, ModelCatalog.OnlyChatModels(onlyEmbeddings).ToArray());
            Assert.False(ModelCatalog.IsChatModel("whisper-1"));
            Assert.True(ModelCatalog.IsChatModel("gpt-5"));
            Assert.False(ModelCatalog.IsChatModel("gpt-live-1"));
            Assert.False(ModelCatalog.IsChatModel("gpt-realtime"));
        }

        [Fact]
        public async Task Free_limit_error_points_a_go_subscriber_to_the_go_template()
        {
            var body = "{\"error\":{\"type\":\"FreeUsageLimitError\",\"message\":\"Free usage limit reached. Free models work in OpenCode; subscribe to OpenCode Go to keep going: https://opencode.ai/go\"}}";
            var handler = new FakeHandler((i, r, b) => FakeHandler.Json((HttpStatusCode)429, body));

            var ex = await Assert.ThrowsAsync<AgentException>(() => new OpenAiChatClient(new HttpClient(handler), Provider("https://opencode.ai/zen/v1"))
                .CompleteAsync("deepseek-v4.1-flash-free", new List<JObject>(), new List<JObject>(), null, null, CancellationToken.None));

            Assert.Contains("choose the “OpenCode Go” template", ex.Message);
            Assert.Contains("Free usage limit reached", ex.Message);
        }
    }
}
