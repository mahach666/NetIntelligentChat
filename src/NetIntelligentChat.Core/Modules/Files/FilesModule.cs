using System.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// Модуль «Файлы»: агент читает, ищет и (с подтверждением) правит файлы в папках, которые разрешил пользователь.
    /// Выключен по умолчанию в настройках; без модуля раздел файлов исчезает из окна настроек.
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
            context.Capabilities.FileFolders = policy.Grants.Select(g => g.Path + (g.Write ? " (чтение и запись)" : " (чтение)")).ToList();
        }
    }
}
