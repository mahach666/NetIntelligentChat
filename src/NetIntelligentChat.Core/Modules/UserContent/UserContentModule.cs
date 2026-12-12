using System.Collections.Generic;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// The Rules and commands module: files from the instructions folder are added to the system prompt, files from the commands folder
    /// become chat commands ("/name").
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
