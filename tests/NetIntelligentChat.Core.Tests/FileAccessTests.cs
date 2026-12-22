using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Modules;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    internal sealed class FakeFolderRequester : IFolderRequester
    {
        public List<(string Folder, bool Write)> Asked { get; } = new List<(string, bool)>();
        public bool Allow { get; set; } = true;

        public Task<FolderGrant> RequestAsync(string folder, bool write, CancellationToken cancellation)
        {
            Asked.Add((folder, write));
            if (!Allow)
                throw new ToolFailure("declined by the test", declined: true);
            return Task.FromResult(new FolderGrant { Path = folder, Write = write });
        }
    }

    internal sealed class FakeAccessMemory : IAccessMemory
    {
        public List<FolderGrant> Folders { get; } = new List<FolderGrant>();
        public List<string> Hosts { get; } = new List<string>();
        public Exception Throw { get; set; }

        public void RememberFolder(FolderGrant grant)
        {
            if (Throw != null)
                throw Throw;
            Folders.Add(grant);
        }

        public void RememberWebHost(string host)
        {
            if (Throw != null)
                throw Throw;
            Hosts.Add(host);
        }
    }

    public class FolderPolicyAccessTests
    {
        [Fact]
        public void Read_anywhere_opens_every_folder_for_reading_but_not_for_writing()
        {
            using (var dir = new TempDirectory())
            using (var other = new TempDirectory())
            {
                var policy = new FolderPolicy(new FolderGrant[0], readAnywhere: true);

                Assert.True(policy.IsUsable);
                Assert.Equal(Path.Combine(other.Path, "a.txt"), policy.Authorize(Path.Combine(other.Path, "a.txt"), false));
                var ex = Assert.Throws<ToolFailure>(() => policy.Authorize(Path.Combine(other.Path, "a.txt"), true));
                Assert.Contains("changing files needs a folder with the write right", ex.Message);
            }
        }

        [Fact]
        public void Read_anywhere_keeps_service_folders_closed_and_write_needs_its_own_grant()
        {
            using (var dir = new TempDirectory())
            using (var work = new TempDirectory())
            {
                var secrets = Path.Combine(dir.Path, "ChatSettings");
                Directory.CreateDirectory(secrets);
                var policy = new FolderPolicy(new[] { new FolderGrant { Path = work.Path, Write = true } }, new[] { secrets }, readAnywhere: true);

                Assert.Throws<ToolFailure>(() => policy.Authorize(Path.Combine(secrets, "settings.json"), false));
                Assert.Equal(Path.Combine(dir.Path, "x.txt"), policy.Authorize(Path.Combine(dir.Path, "x.txt"), false));
                Assert.Throws<ToolFailure>(() => policy.Authorize(Path.Combine(dir.Path, "x.txt"), true));
                Assert.Equal(Path.Combine(work.Path, "x.txt"), policy.Authorize(Path.Combine(work.Path, "x.txt"), true));
            }
        }

        [Fact]
        public void Refusals_say_what_is_wrong_and_where_to_fix_it()
        {
            using (var dir = new TempDirectory())
            using (var other = new TempDirectory())
            {
                var empty = new FolderPolicy(new FolderGrant[0]);
                var noFolder = Assert.Throws<ToolFailure>(() => empty.Authorize(Path.Combine(dir.Path, "a.txt"), false));
                Assert.Contains("File access is on, but no folder is allowed yet", noFolder.Message);
                Assert.Contains("Access → Files", noFolder.Message);
                Assert.Contains(dir.Path, noFolder.Message);

                var relative = Assert.Throws<ToolFailure>(() => empty.Authorize("a.txt", false));
                Assert.Contains("full path is needed", relative.Message);

                var policy = new FolderPolicy(new[] { new FolderGrant { Path = dir.Path } });
                var outside = Assert.Throws<ToolFailure>(() => policy.Authorize(Path.Combine(other.Path, "a.txt"), false));
                Assert.Contains("outside the allowed folders", outside.Message);
                Assert.Contains(dir.Path, outside.Message);
                Assert.Contains("allow reading any folder", outside.Message);
            }
        }

        [Fact]
        public async Task A_folder_outside_the_list_is_asked_for_once_and_then_used()
        {
            using (var dir = new TempDirectory())
            using (var other = new TempDirectory())
            {
                var requester = new FakeFolderRequester();
                var policy = new FolderPolicy(new[] { new FolderGrant { Path = dir.Path } }, requester: requester);
                var file = Path.Combine(other.Path, "a.txt");
                File.WriteAllText(file, "x");

                Assert.True(policy.CanAsk);
                Assert.Equal(file, await policy.AuthorizeAsync(file, false));
                Assert.Equal(file, await policy.AuthorizeAsync(file, false));

                var asked = Assert.Single(requester.Asked);
                Assert.Equal(other.Path, asked.Folder);
                Assert.False(asked.Write);
            }
        }

        [Fact]
        public async Task The_folder_itself_is_asked_for_when_the_path_is_a_folder_that_does_not_exist_yet()
        {
            using (var other = new TempDirectory())
            {
                var requester = new FakeFolderRequester();
                var policy = new FolderPolicy(new FolderGrant[0], requester: requester);
                var target = Path.Combine(other.Path, "new-folder");

                await policy.AuthorizeAsync(target, true, pathIsFolder: true);

                var asked = Assert.Single(requester.Asked);
                Assert.Equal(target, asked.Folder);
                Assert.True(asked.Write);
            }
        }

        [Fact]
        public async Task A_declined_card_is_a_declined_failure_and_nothing_is_granted()
        {
            using (var other = new TempDirectory())
            {
                var requester = new FakeFolderRequester { Allow = false };
                var policy = new FolderPolicy(new FolderGrant[0], requester: requester);

                var ex = await Assert.ThrowsAsync<ToolFailure>(() => policy.AuthorizeAsync(Path.Combine(other.Path, "a.txt"), false));

                Assert.True(ex.Declined);
                Assert.Empty(policy.Grants);
            }
        }

        [Fact]
        public async Task Service_folders_are_never_offered_on_a_card()
        {
            using (var dir = new TempDirectory())
            {
                var secrets = Path.Combine(dir.Path, "Settings");
                Directory.CreateDirectory(secrets);
                var requester = new FakeFolderRequester();
                var policy = new FolderPolicy(new FolderGrant[0], new[] { secrets }, requester: requester);

                await Assert.ThrowsAsync<ToolFailure>(() => policy.AuthorizeAsync(Path.Combine(secrets, "settings.json"), false));

                Assert.Empty(requester.Asked);
            }
        }

        [Fact]
        public async Task A_read_only_folder_asks_for_the_write_right_and_keeps_one_entry()
        {
            using (var dir = new TempDirectory())
            {
                var requester = new FakeFolderRequester();
                var policy = new FolderPolicy(new[] { new FolderGrant { Path = dir.Path, Write = false } }, requester: requester);

                await policy.AuthorizeAsync(Path.Combine(dir.Path, "a.txt"), true);

                var asked = Assert.Single(requester.Asked);
                Assert.True(asked.Write);
                var grant = Assert.Single(policy.Grants);
                Assert.True(grant.Write);
            }
        }

        [Fact]
        public void The_same_folder_written_two_ways_counts_once_and_write_wins()
        {
            using (var dir = new TempDirectory())
            {
                var policy = new FolderPolicy(new[]
                {
                    new FolderGrant { Path = dir.Path, Write = false },
                    new FolderGrant { Path = dir.Path + Path.DirectorySeparatorChar, Write = true },
                });

                var grant = Assert.Single(policy.Grants);
                Assert.True(grant.Write);
            }
        }
    }

    public class FileAccessBrokerTests
    {
        private sealed class Rig : IDisposable
        {
            public TempDirectory Work = new TempDirectory();
            public TempDirectory Other = new TempDirectory();
            public FileAccessSettings Settings = new FileAccessSettings { Enabled = true };
            public FakeConfirmations Confirmations = new FakeConfirmations();
            public FakeAccessMemory Memory = new FakeAccessMemory();
            public List<string> Log = new List<string>();
            public FileAccessBroker Broker;

            public Rig()
            {
                Broker = new FileAccessBroker(() => Settings, new string[0], Confirmations, Memory, (name, data) => Log.Add(name));
            }

            public void Dispose()
            {
                Work.Dispose();
                Other.Dispose();
            }
        }

        [Fact]
        public void Switched_off_means_no_policy_and_enabled_with_an_empty_list_still_gives_one()
        {
            using (var rig = new Rig())
            {
                rig.Settings.Enabled = false;
                Assert.False(rig.Broker.Enabled);
                Assert.Null(rig.Broker.CurrentPolicy());

                rig.Settings.Enabled = true;
                var policy = rig.Broker.CurrentPolicy();
                Assert.True(rig.Broker.Enabled);
                Assert.NotNull(policy);
                Assert.False(policy.HasFolders);
                Assert.True(policy.CanAsk);
                Assert.True(policy.IsUsable);
            }
        }

        [Fact]
        public void A_changed_setting_applies_to_the_next_call_without_a_restart()
        {
            using (var rig = new Rig())
            {
                Assert.False(rig.Broker.CurrentPolicy().ReadAnywhere);

                rig.Settings.ReadAnywhere = true;
                rig.Settings.Folders.Add(new FolderGrant { Path = rig.Work.Path, Write = true });
                var policy = rig.Broker.CurrentPolicy();

                Assert.True(policy.ReadAnywhere);
                Assert.Equal(rig.Work.Path, Assert.Single(policy.Grants).Path);
            }
        }

        [Fact]
        public async Task The_card_names_the_folder_and_offers_for_this_chat_or_always()
        {
            using (var rig = new Rig())
            {
                await rig.Broker.RequestAsync(rig.Other.Path, false, CancellationToken.None);

                var request = Assert.Single(rig.Confirmations.Requests);
                Assert.Equal("Read files from a folder", request.Title);
                Assert.Equal("Allow for this chat", request.ConfirmLabel);
                Assert.Equal("Always allow", request.RememberLabel);
                Assert.Contains(request.Lines, l => l.Contains(rig.Other.Path));
            }
        }

        [Fact]
        public async Task A_write_card_says_that_changes_are_still_confirmed()
        {
            using (var rig = new Rig())
            {
                await rig.Broker.RequestAsync(rig.Other.Path, true, CancellationToken.None);

                var request = Assert.Single(rig.Confirmations.Requests);
                Assert.Equal("Change files in a folder", request.Title);
                Assert.Contains(request.Lines, l => l.Contains("confirmed with a card"));
            }
        }

        [Fact]
        public async Task A_whole_drive_gets_a_warning_line()
        {
            using (var rig = new Rig())
            {
                var root = Path.GetPathRoot(Path.GetTempPath());

                await rig.Broker.RequestAsync(root, false, CancellationToken.None);

                Assert.Contains(rig.Confirmations.Requests[0].Lines, l => l.Contains("whole drive"));
            }
        }

        [Fact]
        public async Task Allow_for_this_chat_is_not_saved_and_is_forgotten_with_the_chat()
        {
            using (var rig = new Rig())
            {
                rig.Confirmations.Decision = ConfirmationDecision.Approved;

                await rig.Broker.RequestAsync(rig.Other.Path, false, CancellationToken.None);

                Assert.Empty(rig.Memory.Folders);
                Assert.Contains(rig.Broker.CurrentPolicy().Grants, g => g.Path == rig.Other.Path);

                rig.Broker.ForgetChatGrants();
                Assert.DoesNotContain(rig.Broker.CurrentPolicy().Grants, g => g.Path == rig.Other.Path);
            }
        }

        [Fact]
        public async Task Always_allow_is_saved_through_the_host_and_also_applies_at_once()
        {
            using (var rig = new Rig())
            {
                rig.Confirmations.Decision = ConfirmationDecision.ApprovedAlways;

                await rig.Broker.RequestAsync(rig.Other.Path, true, CancellationToken.None);

                var saved = Assert.Single(rig.Memory.Folders);
                Assert.Equal(rig.Other.Path, saved.Path);
                Assert.True(saved.Write);
                Assert.Contains(rig.Broker.CurrentPolicy().Grants, g => g.Path == rig.Other.Path && g.Write);
            }
        }

        [Fact]
        public async Task A_failed_save_does_not_take_back_the_permission_and_is_logged()
        {
            using (var rig = new Rig())
            {
                rig.Confirmations.Decision = ConfirmationDecision.ApprovedAlways;
                rig.Memory.Throw = new IOException("disk is full");

                await rig.Broker.RequestAsync(rig.Other.Path, false, CancellationToken.None);

                Assert.Contains("access-remember-failed", rig.Log);
                Assert.Contains(rig.Broker.CurrentPolicy().Grants, g => g.Path == rig.Other.Path);
            }
        }

        [Theory]
        [InlineData(ConfirmationDecision.Rejected)]
        [InlineData(ConfirmationDecision.TimedOut)]
        [InlineData(ConfirmationDecision.Cancelled)]
        public async Task Anything_but_yes_is_a_declined_failure_and_grants_nothing(ConfirmationDecision decision)
        {
            using (var rig = new Rig())
            {
                rig.Confirmations.Decision = decision;

                var ex = await Assert.ThrowsAsync<ToolFailure>(() => rig.Broker.RequestAsync(rig.Other.Path, false, CancellationToken.None));

                Assert.True(ex.Declined);
                Assert.Contains(rig.Other.Path, ex.Message);
                Assert.Empty(rig.Broker.CurrentPolicy().Grants);
                Assert.Empty(rig.Memory.Folders);
            }
        }
    }

    public class FileToolsWithAskingTests
    {
        private sealed class TestPreview : IFilePreview
        {
            public string Description => " Supports PDF.";
            public bool Supports(string extension) => extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase);
            public int Calls { get; private set; }

            public Task<McpToolResult> ReadAsync(string name, byte[] data, int page, CancellationToken cancellation)
            {
                Calls++;
                Assert.Equal("test.pdf", name);
                Assert.Equal(2, page);
                Assert.Equal(new byte[] { 0, 1, 2 }, data);
                return Task.FromResult(McpToolResult.Ok("preview"));
            }
        }

        [Fact]
        public async Task File_previews_obey_folder_grants_and_the_configured_byte_limit()
        {
            using var dir = new TempDirectory();
            using var outside = new TempDirectory();
            var preview = new TestPreview();
            var policy = new FolderPolicy(new[] { new FolderGrant { Path = dir.Path } });
            var tools = new FileTools(() => policy, new WriteModeSwitch(), new FakeConfirmations(), 4, null, preview);
            var path = Path.Combine(dir.Path, "test.pdf");
            var other = Path.Combine(outside.Path, "test.pdf");
            var data = new byte[] { 0, 1, 2 };
            File.WriteAllBytes(other, data);
            File.WriteAllBytes(path, new byte[4097]);
            var request = new JObject { ["path"] = other, ["offset"] = 2 };
            Assert.True((await tools.CallAsync("fs_read", request, CancellationToken.None)).IsError);
            request["path"] = path;
            Assert.True((await tools.CallAsync("fs_read", request, CancellationToken.None)).IsError);
            Assert.Equal(0, preview.Calls);
            File.WriteAllBytes(path, data);
            Assert.Equal("preview", (await tools.CallAsync("fs_read", request, CancellationToken.None)).Text);
            Assert.Equal(1, preview.Calls);
        }

        private sealed class Rig : IDisposable
        {
            public TempDirectory Other = new TempDirectory();
            public FileAccessSettings Settings = new FileAccessSettings { Enabled = true };
            public FakeConfirmations Confirmations = new FakeConfirmations();
            public WriteModeSwitch Mode = new WriteModeSwitch();
            public FileAccessBroker Broker;
            public FileTools Tools;

            public Rig()
            {
                Broker = new FileAccessBroker(() => Settings, new string[0], Confirmations);
                Tools = new FileTools(Broker.CurrentPolicy, Mode, Confirmations);
            }

            public async Task<McpToolResult> Call(string name, object args) => await Tools.CallAsync(name, JObject.FromObject(args), CancellationToken.None);

            public void Dispose() => Other.Dispose();
        }

        [Fact]
        public void Enabled_with_an_empty_list_still_offers_the_tools_and_off_offers_none()
        {
            using (var rig = new Rig())
            {
                Assert.Equal(new[] { "fs_list", "fs_read", "fs_search" }, rig.Tools.ListTools().Select(t => t.Name).ToArray());

                rig.Mode.Set(WriteMode.ReadWrite);
                Assert.Equal(5, rig.Tools.ListTools().Count);

                rig.Settings.Enabled = false;
                Assert.Empty(rig.Tools.ListTools());
            }
        }

        [Fact]
        public async Task Reading_outside_the_list_asks_once_per_folder()
        {
            using (var rig = new Rig())
            {
                File.WriteAllText(Path.Combine(rig.Other.Path, "a.txt"), "hello");
                File.WriteAllText(Path.Combine(rig.Other.Path, "b.txt"), "world");

                var first = await rig.Call("fs_read", new { path = Path.Combine(rig.Other.Path, "a.txt") });
                var second = await rig.Call("fs_read", new { path = Path.Combine(rig.Other.Path, "b.txt") });
                var listing = await rig.Call("fs_list", new { path = rig.Other.Path });

                Assert.False(first.IsError);
                Assert.Contains("hello", first.Text);
                Assert.False(second.IsError);
                Assert.False(listing.IsError);
                var card = Assert.Single(rig.Confirmations.Requests);
                Assert.Equal("Read files from a folder", card.Title);
                Assert.Contains(card.Lines, l => l.Contains(rig.Other.Path));
            }
        }

        [Fact]
        public async Task Refusing_the_card_gives_the_model_a_declined_answer_it_should_not_repeat()
        {
            using (var rig = new Rig())
            {
                rig.Confirmations.Decision = ConfirmationDecision.Rejected;
                File.WriteAllText(Path.Combine(rig.Other.Path, "a.txt"), "hello");

                var result = await rig.Call("fs_read", new { path = Path.Combine(rig.Other.Path, "a.txt") });

                Assert.True(result.IsError);
                Assert.True(result.IsDeclined);
                Assert.Contains("did not allow", result.Text);
                Assert.Contains(rig.Other.Path, result.Text);
            }
        }

        [Fact]
        public async Task Read_anywhere_reads_without_a_card()
        {
            using (var rig = new Rig())
            {
                rig.Settings.ReadAnywhere = true;
                File.WriteAllText(Path.Combine(rig.Other.Path, "a.txt"), "hello");

                var result = await rig.Call("fs_read", new { path = Path.Combine(rig.Other.Path, "a.txt") });

                Assert.False(result.IsError);
                Assert.Empty(rig.Confirmations.Requests);
            }
        }

        [Fact]
        public async Task Writing_outside_the_list_asks_for_the_folder_first_and_then_for_the_change()
        {
            using (var rig = new Rig())
            {
                rig.Mode.Set(WriteMode.ReadWrite);
                var path = Path.Combine(rig.Other.Path, "new.txt");

                var result = await rig.Call("fs_write", new { path, content = "text" });

                Assert.False(result.IsError);
                Assert.Equal("text", File.ReadAllText(path));
                Assert.Equal(2, rig.Confirmations.Requests.Count);
                Assert.Equal("Change files in a folder", rig.Confirmations.Requests[0].Title);
            }
        }

        [Fact]
        public async Task Writing_in_read_only_mode_is_refused_before_any_folder_card()
        {
            using (var rig = new Rig())
            {
                var result = await rig.Call("fs_write", new { path = Path.Combine(rig.Other.Path, "new.txt"), content = "text" });

                Assert.True(result.IsError);
                Assert.Empty(rig.Confirmations.Requests);
            }
        }

        [Fact]
        public async Task When_access_is_switched_off_the_error_says_so_and_where_to_turn_it_on()
        {
            using (var rig = new Rig())
            {
                rig.Settings.Enabled = false;

                var result = await rig.Call("fs_list", new { path = rig.Other.Path });

                Assert.True(result.IsError);
                Assert.Contains("turned off", result.Text);
                Assert.Contains("Access → Files", result.Text);
                Assert.Empty(rig.Confirmations.Requests);
            }
        }

        [Fact]
        public async Task A_service_folder_is_refused_without_a_card_even_when_reading_anywhere()
        {
            using (var rig = new Rig())
            {
                var secrets = Path.Combine(rig.Other.Path, "service");
                Directory.CreateDirectory(secrets);
                rig.Settings.ReadAnywhere = true;
                var broker = new FileAccessBroker(() => rig.Settings, new[] { secrets }, rig.Confirmations);
                var tools = new FileTools(broker.CurrentPolicy, rig.Mode, rig.Confirmations);

                var result = await tools.CallAsync("fs_list", JObject.FromObject(new { path = secrets }), CancellationToken.None);

                Assert.True(result.IsError);
                Assert.Contains("service folder", result.Text);
                Assert.Empty(rig.Confirmations.Requests);
            }
        }
    }

    public class WebAccessChoiceTests
    {
        private static HttpResponseMessage Page() =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok", new UTF8Encoding(false), "text/plain") };

        private static async Task<McpToolResult> Fetch(WebTools tools, string url) =>
            await tools.CallAsync("web_fetch", new JObject { ["url"] = url }, CancellationToken.None);

        [Fact]
        public async Task Allow_all_visits_any_host_without_a_card()
        {
            var handler = new FakeHandler((i, r, b) => Page());
            var confirmations = new FakeConfirmations();
            var tools = new WebTools(new HttpClient(handler), confirmations, null, allowAll: true);

            Assert.False((await Fetch(tools, "https://one.test/a")).IsError);
            Assert.False((await Fetch(tools, "https://two.test/b")).IsError);

            Assert.Empty(confirmations.Requests);
        }

        [Fact]
        public async Task A_star_in_the_host_list_means_the_same_as_allow_all()
        {
            var handler = new FakeHandler((i, r, b) => Page());
            var confirmations = new FakeConfirmations();
            var tools = new WebTools(new HttpClient(handler), confirmations, "wiki.corp.local, *");

            Assert.False((await Fetch(tools, "https://anything.test/a")).IsError);

            Assert.Empty(confirmations.Requests);
        }

        [Fact]
        public async Task The_card_offers_always_allow_and_for_this_chat_stays_unsaved()
        {
            var handler = new FakeHandler((i, r, b) => Page());
            var confirmations = new FakeConfirmations { Decision = ConfirmationDecision.Approved };
            var memory = new FakeAccessMemory();
            var tools = new WebTools(new HttpClient(handler), confirmations, null, null, false, memory);

            await Fetch(tools, "https://example.test/a");

            Assert.Equal("Always allow this host", Assert.Single(confirmations.Requests).RememberLabel);
            Assert.Empty(memory.Hosts);
        }

        [Fact]
        public async Task Always_allow_saves_the_host_and_does_not_ask_again()
        {
            var handler = new FakeHandler((i, r, b) => Page());
            var confirmations = new FakeConfirmations { Decision = ConfirmationDecision.ApprovedAlways };
            var memory = new FakeAccessMemory();
            var tools = new WebTools(new HttpClient(handler), confirmations, null, null, false, memory);

            Assert.False((await Fetch(tools, "https://example.test/a")).IsError);
            Assert.False((await Fetch(tools, "https://example.test/b")).IsError);

            Assert.Single(confirmations.Requests);
            Assert.Equal("example.test", Assert.Single(memory.Hosts));
        }

        [Fact]
        public async Task A_failed_save_still_lets_the_page_through()
        {
            var handler = new FakeHandler((i, r, b) => Page());
            var confirmations = new FakeConfirmations { Decision = ConfirmationDecision.ApprovedAlways };
            var memory = new FakeAccessMemory { Throw = new UnauthorizedAccessException("denied") };
            var tools = new WebTools(new HttpClient(handler), confirmations, null, null, false, memory);

            Assert.False((await Fetch(tools, "https://example.test/a")).IsError);
        }
    }

    public class AccessSettingsTests
    {
        [Fact]
        public void The_new_flags_are_off_by_default_and_survive_a_copy()
        {
            var settings = new ChatSettings();
            Assert.False(settings.Files.ReadAnywhere);
            Assert.False(settings.Web.AllowAllHosts);

            settings.Files.ReadAnywhere = true;
            settings.Web.AllowAllHosts = true;
            var copy = settings.Clone();

            Assert.True(copy.Files.ReadAnywhere);
            Assert.True(copy.Web.AllowAllHosts);
        }

        [Theory]
        [InlineData("C:\\a ; запись", true)]
        [InlineData("C:\\a ; Запись", true)]
        [InlineData("C:\\a ; чтение", false)]
        public void Russian_flag_words_from_the_hint_are_understood(string line, bool write)
        {
            var only = Assert.Single(SettingsText.ParseFolders(line));

            Assert.Equal(write, only.Write);
            Assert.DoesNotContain(";", only.Path);
        }

        [Fact]
        public void The_prompt_tells_the_model_how_files_work_now()
        {
            var profile = new ChatProfile { AppName = "Pilot" };

            var anywhere = ChatPrompts.System(profile, null, new PromptCapabilities { Files = true, FilesReadAnywhere = true, FilesAsk = true });
            Assert.Contains("any folder", anywhere);
            Assert.DoesNotContain("the user gets a card", anywhere);

            var asking = ChatPrompts.System(profile, null, new PromptCapabilities { Files = true, FilesAsk = true });
            Assert.Contains("no folder is open in advance", asking);
            Assert.Contains("the user gets a card", asking);

            var listed = ChatPrompts.System(profile, null, new PromptCapabilities { Files = true, FileFolders = new[] { @"C:\Docs (read)" } });
            Assert.Contains(@"C:\Docs (read)", listed);

            var filesOff = ChatPrompts.System(profile, null, new PromptCapabilities { FilesOff = true });
            Assert.Contains("Computer files are turned off", filesOff);
            Assert.Contains("Access → Files", filesOff);

            var webOff = ChatPrompts.System(profile, null, new PromptCapabilities { WebOff = true });
            Assert.Contains("Network access (web_fetch) is turned off", webOff);
            Assert.DoesNotContain("Source priority", webOff);
        }
    }

    public class AccessModulesTests
    {
        private static ToolModuleContext Context(ChatSettings settings, TempDirectory dir, FileAccessBroker broker = null) => new ToolModuleContext
        {
            Settings = settings,
            Paths = ChatPaths.ForLocalAppData(dir.Path, "Host"),
            Confirmations = new FakeConfirmations(),
            Mode = new WriteModeSwitch(WriteMode.ReadOnly),
            Log = (n, d) => { },
            Http = () => new HttpClient(),
            HttpNoRedirect = () => new HttpClient(),
            Providers = new List<IMcpToolProvider>(),
            Owned = new List<IMcpToolProvider>(),
            Capabilities = new PromptCapabilities(),
            FileAccess = broker,
        };

        [Fact]
        public void Files_on_with_no_folders_still_plugs_in_the_tools_when_the_user_can_be_asked()
        {
            using (var dir = new TempDirectory())
            {
                var settings = new ChatSettings();
                settings.Files.Enabled = true;
                var broker = new FileAccessBroker(() => settings.Files, new string[0], new FakeConfirmations());
                var context = Context(settings, dir, broker);

                new FilesModule().ContributeTools(context);

                Assert.Single(context.Providers);
                Assert.True(context.Capabilities.Files);
                Assert.True(context.Capabilities.FilesAsk);
                Assert.False(context.Capabilities.FilesOff);
            }
        }

        [Fact]
        public void Without_a_broker_an_empty_list_adds_nothing_as_before()
        {
            using (var dir = new TempDirectory())
            {
                var settings = new ChatSettings();
                settings.Files.Enabled = true;
                var context = Context(settings, dir);

                new FilesModule().ContributeTools(context);

                Assert.Empty(context.Providers);
            }
        }

        [Fact]
        public void Without_a_broker_read_anywhere_alone_is_enough()
        {
            using (var dir = new TempDirectory())
            {
                var settings = new ChatSettings();
                settings.Files.Enabled = true;
                settings.Files.ReadAnywhere = true;
                var context = Context(settings, dir);

                new FilesModule().ContributeTools(context);

                Assert.Single(context.Providers);
                Assert.True(context.Capabilities.FilesReadAnywhere);
                Assert.False(context.Capabilities.FilesAsk);
            }
        }

        [Fact]
        public void Switched_off_modules_tell_the_prompt_that_they_are_off()
        {
            using (var dir = new TempDirectory())
            {
                var context = Context(new ChatSettings(), dir);

                new WebModule().ContributeTools(context);
                new FilesModule().ContributeTools(context);

                Assert.Empty(context.Providers);
                Assert.True(context.Capabilities.FilesOff);
                Assert.True(context.Capabilities.WebOff);
                Assert.False(context.Capabilities.Any);
            }
        }

        [Fact]
        public void The_web_module_passes_allow_all_on()
        {
            using (var dir = new TempDirectory())
            {
                var settings = new ChatSettings();
                settings.Web.Enabled = true;
                settings.Web.AllowAllHosts = true;
                var context = Context(settings, dir);

                new WebModule().ContributeTools(context);

                Assert.Single(context.Providers);
                Assert.True(context.Capabilities.Web);
            }
        }
    }
}
