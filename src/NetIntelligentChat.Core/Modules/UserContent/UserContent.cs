using System;
using NetIntelligentChat.Core.Localization;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace NetIntelligentChat.Core.Extensions
{
    /// <summary>
    /// Instructions from the user and the company: .md and .txt files in the instructions folder are added to the system prompt (like AGENTS.md in OpenCode).
    /// That way rules about terminology and documents are set with files, without editing the settings.
    /// </summary>
    public static class InstructionFiles
    {
        public const int MaxTotalChars = 20000;
        public const int MaxFileChars = 8000;

        public static string Load(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return "";
            var text = new StringBuilder();
            IEnumerable<string> files;
            try
            {
                files = Directory.GetFiles(folder).Where(f => IsText(f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return "";
            }
            foreach (var file in files)
            {
                string content;
                try
                {
                    content = File.ReadAllText(file, Encoding.UTF8).Trim();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    continue;
                }
                if (content.Length == 0)
                    continue;
                if (content.Length > MaxFileChars)
                    content = content.Substring(0, MaxFileChars) + "\n…[file truncated]";
                if (text.Length + content.Length > MaxTotalChars)
                    break;
                text.AppendLine("### " + Path.GetFileNameWithoutExtension(file));
                text.AppendLine(content);
                text.AppendLine();
            }
            return text.ToString().TrimEnd();
        }

        private static bool IsText(string file)
        {
            var extension = Path.GetExtension(file).ToLowerInvariant();
            return extension == ".md" || extension == ".txt";
        }
    }

    /// <summary>A chat command: a request template in a file of the commands folder. Called as "/name arguments"; in the template $ARGUMENTS is replaced with the arguments.</summary>
    public sealed class SlashCommand
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public string Template { get; set; }
    }

    public enum SlashKind
    {
        /// <summary>An ordinary message, not a command.</summary>
        None,

        /// <summary>The command was found: <see cref="SlashResult.Text"/> is the ready request to the agent.</summary>
        Expanded,

        /// <summary>"/help" or an unknown command: <see cref="SlashResult.Text"/> is a hint for the user, nothing goes to the agent.</summary>
        Local,
    }

    public sealed class SlashResult
    {
        public SlashKind Kind { get; set; }
        public string Text { get; set; }
    }

    public static class SlashCommands
    {
        public const string ArgumentsPlaceholder = "$ARGUMENTS";

        /// <summary>Reads the commands: the file name without the extension, the description from the first line like "# description", the rest is the template.</summary>
        public static IReadOnlyList<SlashCommand> Load(string folder)
        {
            var result = new List<SlashCommand>();
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return result;
            try
            {
                foreach (var file in Directory.GetFiles(folder, "*.md").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileNameWithoutExtension(file).Trim().ToLowerInvariant().Replace(' ', '-');
                    if (name.Length == 0 || name == "help")
                        continue;
                    var lines = File.ReadAllText(file, Encoding.UTF8).Replace("\r\n", "\n").Split('\n').ToList();
                    var description = "";
                    if (lines.Count > 0 && lines[0].StartsWith("#", StringComparison.Ordinal))
                    {
                        description = lines[0].TrimStart('#').Trim();
                        lines.RemoveAt(0);
                    }
                    var template = string.Join("\n", lines).Trim();
                    if (template.Length > 0)
                        result.Add(new SlashCommand { Name = name, Description = description, Template = template });
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // The folder is unavailable: there are no commands.
            }
            return result;
        }

        public static SlashResult Resolve(string input, IReadOnlyList<SlashCommand> commands)
        {
            var text = (input ?? "").Trim();
            if (!text.StartsWith("/", StringComparison.Ordinal) || text.Length == 1 || char.IsWhiteSpace(text[1]) || text.StartsWith("//", StringComparison.Ordinal))
                return new SlashResult { Kind = SlashKind.None, Text = input };

            var space = text.IndexOfAny(new[] { ' ', '\t', '\n' });
            var name = (space < 0 ? text.Substring(1) : text.Substring(1, space - 1)).ToLowerInvariant();
            var arguments = space < 0 ? "" : text.Substring(space + 1).Trim();

            if (name == "help")
                return new SlashResult { Kind = SlashKind.Local, Text = Help(commands) };

            var command = (commands ?? new SlashCommand[0]).FirstOrDefault(c => c.Name == name);
            if (command == null)
            {
                // A path like "/home/user" or "/nothing": if there is no such command, it is just the user's text.
                return name.All(c => char.IsLetterOrDigit(c) || c == '-')
                    ? new SlashResult { Kind = SlashKind.Local, Text = Loc.F("Command “/{0}” not found.", name) + "\n" + Help(commands) }
                    : new SlashResult { Kind = SlashKind.None, Text = input };
            }

            var expanded = command.Template.Contains(ArgumentsPlaceholder)
                ? command.Template.Replace(ArgumentsPlaceholder, arguments)
                : (arguments.Length == 0 ? command.Template : command.Template + "\n\n" + arguments);
            return new SlashResult { Kind = SlashKind.Expanded, Text = expanded };
        }

        public static string Help(IReadOnlyList<SlashCommand> commands)
        {
            var text = new StringBuilder(Loc.T("Chat commands: /help — this list."));
            foreach (var command in commands ?? new SlashCommand[0])
                text.Append("\n/").Append(command.Name).Append(command.Description.Length > 0 ? " — " + command.Description : "");
            if (commands == null || commands.Count == 0)
                text.Append("\n" + Loc.T("Your own commands are added as .md files in the commands folder: the file name becomes the command name, $ARGUMENTS in the text is replaced with the arguments."));
            return text.ToString();
        }
    }
}
