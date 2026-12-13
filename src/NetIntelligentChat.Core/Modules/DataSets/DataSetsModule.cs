using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// The Result sets module: the host's large selections (search, tree traversal, reading a file) stay in the conversation's memory, and the model gets
    /// the first rows and works with the rest through the set_* tools: filter, group, export to CSV, JSON, XLSX. Without the module the host returns the rows in the answer.
    /// </summary>
    public sealed class DataSetsModule : IToolModule
    {
        public string Id => ModuleIds.DataSets;

        public void ContributeTools(ToolModuleContext context)
        {
            if (context.DataSets == null)
                return;
            FolderPolicy files = null;
            if (context.Settings.Files.Enabled)
            {
                var policy = context.FileAccess?.CurrentPolicy()
                    ?? new FolderPolicy(context.Settings.Files.Folders, context.Paths.Protected, context.Settings.Files.ReadAnywhere);
                if (policy.IsUsable)
                    files = policy;
            }
            context.Providers.Add(DataSetTools.Create(context.DataSets, files, context.Mode, context.Confirmations, context.Log));
            context.Capabilities.DataSets = true;
        }
    }
}
