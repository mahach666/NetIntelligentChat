using System;
using System.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// The Files module: the agent reads, searches and (with confirmation) edits files in the folders the user allowed.
    /// Off by default in the settings; without the module the files section disappears from the settings window.
    /// When it is on, the agent can also ask for a folder that is not in the list: the user gets a card and may allow it for the chat or for good.
    /// </summary>
    public sealed class FilesModule : IToolModule
    {
        public string Id => ModuleIds.Files;
        public IFilePreview Preview { get; set; }

        public void ContributeTools(ToolModuleContext context)
        {
            var settings = context.Settings;
            if (!settings.Files.Enabled)
            {
                context.Capabilities.FilesOff = true;
                return;
            }
            Func<FolderPolicy> policy = context.FileAccess != null
                ? (Func<FolderPolicy>)context.FileAccess.CurrentPolicy
                : () => new FolderPolicy(settings.Files.Folders, context.Paths.Protected, settings.Files.ReadAnywhere);
            var current = policy();
            if (current == null || !current.IsUsable)
                return;
            context.Providers.Add(new FileTools(policy, context.Mode, context.Confirmations, settings.Files.MaxReadKb, context.Log, Preview));
            context.Capabilities.Files = true;
            context.Capabilities.FilesReadAnywhere = current.ReadAnywhere;
            context.Capabilities.FilesAsk = current.CanAsk;
            context.Capabilities.FileFolders = current.Grants.Select(g => g.Path + (g.Write ? " (read and write)" : " (read)")).ToList();
        }
    }
}
