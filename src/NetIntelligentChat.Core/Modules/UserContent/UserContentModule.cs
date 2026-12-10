using System.Collections.Generic;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// Модуль «Правила и команды»: файлы из папки instructions добавляются к системному промпту, файлы из папки commands
    /// становятся командами чата («/имя»).
    /// </summary>
    public sealed class UserContentModule : IToolModule, ICommandModule
    {
        public string Id => ModuleIds.UserContent;

        public void ContributeTools(ToolModuleContext context)
        {
            context.Capabilities.UserInstructions = InstructionFiles.Load(context.Paths.Instructions);
        }

        public IReadOnlyList<SlashCommand> Commands(ChatPaths paths) => SlashCommands.Load(paths.Commands);
    }
}
