using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    public class SettingsTextTests
    {
        [Fact]
        public void Secrets_are_masked_when_formatted()
        {
            var text = SettingsText.FormatEnvironment(new[]
            {
                new EnvVarSetting { Name = "OPENAI_API_KEY", Value = "sk-123", Secret = true },
                new EnvVarSetting { Name = "OPENAI_BASE_URL", Value = "https://x" },
            });

            Assert.Equal("OPENAI_API_KEY=********\nOPENAI_BASE_URL=https://x", text);
            Assert.DoesNotContain("sk-123", text);
        }

        [Fact]
        public void Untouched_mask_keeps_the_stored_secret_and_new_value_replaces_it()
        {
            var existing = new List<EnvVarSetting> { new EnvVarSetting { Name = "DEEPSEEK_API_KEY", Value = "old-secret", Secret = true } };

            var kept = SettingsText.ParseEnvironment("DEEPSEEK_API_KEY=********", existing);
            var replaced = SettingsText.ParseEnvironment("DEEPSEEK_API_KEY=new-secret", existing);

            Assert.Equal("old-secret", kept.Single().Value);
            Assert.True(kept.Single().Secret);
            Assert.Equal("new-secret", replaced.Single().Value);
            Assert.True(replaced.Single().Secret); // по имени видно, что это ключ
        }

        [Fact]
        public void Mask_without_a_previous_value_is_dropped()
        {
            Assert.Empty(SettingsText.ParseEnvironment("FOO_KEY=********", null));
        }

        [Fact]
        public void Comments_blank_and_malformed_lines_are_ignored_and_values_may_contain_equals()
        {
            var parsed = SettingsText.ParseEnvironment("# комментарий\n\nbroken line\nURL=https://x/?a=b\n=novalue", null);

            Assert.Single(parsed);
            Assert.Equal("URL", parsed[0].Name);
            Assert.Equal("https://x/?a=b", parsed[0].Value);
            Assert.False(parsed[0].Secret);
        }

        [Fact]
        public void Header_values_are_always_secret_and_may_contain_colons()
        {
            var parsed = SettingsText.ParseHeaders("api-key: abc:def\nX-Gateway: tok", null);

            Assert.Equal(2, parsed.Count);
            Assert.Equal("abc:def", parsed[0].Value);
            Assert.All(parsed, h => Assert.True(h.Secret));
            Assert.Equal("api-key: ********\nX-Gateway: ********", SettingsText.FormatHeaders(parsed));
        }

        [Fact]
        public void Folders_round_trip_with_write_flag()
        {
            var folders = new List<FolderGrant>
            {
                new FolderGrant { Path = @"C:\Docs", Write = false },
                new FolderGrant { Path = @"D:\Work Space\Reports", Write = true },
            };

            var text = SettingsText.FormatFolders(folders);
            var parsed = SettingsText.ParseFolders(text);

            Assert.Equal("C:\\Docs\nD:\\Work Space\\Reports ; запись", text);
            Assert.Equal(2, parsed.Count);
            Assert.Equal(@"C:\Docs", parsed[0].Path);
            Assert.False(parsed[0].Write);
            Assert.Equal(@"D:\Work Space\Reports", parsed[1].Path);
            Assert.True(parsed[1].Write);
        }

        [Theory]
        [InlineData("C:\\a ; write", true)]
        [InlineData("C:\\a ; RW", true)]
        [InlineData("C:\\a ; чтение", false)]
        [InlineData("\"C:\\a b\"", false)]
        public void Folder_lines_accept_flags_and_quotes(string line, bool write)
        {
            var parsed = SettingsText.ParseFolders(line);

            var only = Assert.Single(parsed);
            Assert.Equal(write, only.Write);
            Assert.DoesNotContain(";", only.Path);
            Assert.DoesNotContain("\"", only.Path);
        }

        [Fact]
        public void Blank_and_comment_folder_lines_are_skipped()
        {
            Assert.Empty(SettingsText.ParseFolders("\n  \n# заметка\n"));
        }

        [Theory]
        [InlineData("OPENAI_API_KEY", true)]
        [InlineData("github_token", true)]
        [InlineData("MY_PASSWORD", true)]
        [InlineData("OPENAI_BASE_URL", false)]
        [InlineData("GOOSE_MODEL", false)]
        public void Secret_names_are_recognised(string name, bool expected) => Assert.Equal(expected, SettingsText.LooksSecret(name));
    }
}
