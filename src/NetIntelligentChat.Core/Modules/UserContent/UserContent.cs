using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace NetIntelligentChat.Core.Extensions
{
    /// <summary>
    /// Инструкции пользователя и компании: файлы .md и .txt в папке instructions добавляются к системному промпту (как AGENTS.md у OpenCode).
    /// Так правила работы с терминологией и документами задаются файлами, без правки настроек.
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
                    content = content.Substring(0, MaxFileChars) + "\n…[файл обрезан]";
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

    /// <summary>Команда чата: шаблон запроса в файле папки commands. Вызывается как «/имя аргументы»; в шаблоне $ARGUMENTS заменяется аргументами.</summary>
    public sealed class SlashCommand
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public string Template { get; set; }
    }

    public enum SlashKind
    {
        /// <summary>Обычное сообщение, не команда.</summary>
        None,

        /// <summary>Команда найдена: <see cref="SlashResult.Text"/> — готовый запрос к агенту.</summary>
        Expanded,

        /// <summary>«/help» или неизвестная команда: <see cref="SlashResult.Text"/> — подсказка для пользователя, агенту ничего не уходит.</summary>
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

        /// <summary>Читает команды: имя файла без расширения, описание из первой строки вида «# описание», остальное шаблон.</summary>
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
                // Папка недоступна: команд нет.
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
                // Путь вроде «/home/user» или «/ничего»: если такой команды нет, это просто текст пользователя.
                return name.All(c => char.IsLetterOrDigit(c) || c == '-')
                    ? new SlashResult { Kind = SlashKind.Local, Text = "Команда «/" + name + "» не найдена.\n" + Help(commands) }
                    : new SlashResult { Kind = SlashKind.None, Text = input };
            }

            var expanded = command.Template.Contains(ArgumentsPlaceholder)
                ? command.Template.Replace(ArgumentsPlaceholder, arguments)
                : (arguments.Length == 0 ? command.Template : command.Template + "\n\n" + arguments);
            return new SlashResult { Kind = SlashKind.Expanded, Text = expanded };
        }

        public static string Help(IReadOnlyList<SlashCommand> commands)
        {
            var text = new StringBuilder("Команды чата: /help — этот список.");
            foreach (var command in commands ?? new SlashCommand[0])
                text.Append("\n/").Append(command.Name).Append(command.Description.Length > 0 ? " — " + command.Description : "");
            if (commands == null || commands.Count == 0)
                text.Append("\nСвои команды добавляются файлами .md в папку commands: имя файла становится именем команды, $ARGUMENTS в тексте заменяется аргументами.");
            return text.ToString();
        }
    }
}
