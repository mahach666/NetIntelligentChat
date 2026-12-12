using System.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// The Files module: the agent reads, searches and (with confirmation) edits files in the folders the user allowed.
    /// Off by default in the settings; without the module the files section disappears from the settings window.
    /// </summary>
    public sealed class FilesModule : IToolModule
    {
        public string Id => ModuleIds.Files;

        public void ContributeTools(ToolModuleContext context)
        {
            var settings = context.Settings;
            if (!settings.Files.Enabled)
                return;
            var policy = new FolderPolicy(settings.Files.Folders, context.Paths.Protected);
            if (!policy.HasFolders)
                return;
            context.Providers.Add(new FileTools(policy, context.Mode, context.Confirmations, settings.Files.MaxReadKb, context.Log));
            context.Capabilities.FileFolders = policy.Grants.Select(g => g.Path + (g.Write ? " (read and write)" : " (read)")).ToList();
        }
    }
}
