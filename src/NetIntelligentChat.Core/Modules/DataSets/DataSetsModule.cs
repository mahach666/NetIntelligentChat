using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// Модуль «Наборы результатов»: большие выборки хозяина (поиск, обход дерева, чтение файла) остаются в памяти беседы, а модель получает
    /// первые строки и работает с остальными инструментами set_*: фильтр, группировка, выгрузка в CSV, JSON, XLSX. Без модуля хозяин отдаёт строки в ответе.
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
                var policy = new FolderPolicy(context.Settings.Files.Folders, context.Paths.Protected);
                if (policy.HasFolders)
                    files = policy;
            }
            context.Providers.Add(DataSetTools.Create(context.DataSets, files, context.Mode, context.Confirmations, context.Log));
            context.Capabilities.DataSets = true;
        }
    }
}
