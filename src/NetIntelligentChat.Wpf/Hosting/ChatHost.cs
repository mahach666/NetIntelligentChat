using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.History;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Wpf.Hosting
{
    /// <summary>
    /// Хозяин чата внутри приложения: собирает настройки, журнал, историю, инструменты приложения и модули, открывает вкладку чата
    /// и создаёт агента. Создаётся через <see cref="ChatHostBuilder"/>. Ничего не знает о конкретном приложении: всё своё оно
    /// передаёт профилем, фабрикой инструментов, контекстом и местом показа.
    /// </summary>
    internal sealed class ChatHost : IConfirmationService, IDisposable
    {
        private readonly IChatSurface _surface;
        private readonly List<IChatModule> _modules;
        private readonly object _gate = new object();
        private readonly Func<string> _hostLanguage;
        private HttpClient _http;
        private HttpClient _httpNoRedirect;
        private IChatHistory _history;
        private ChatView _view;
        private bool _stopped;

        internal ChatHost(ChatHostBuilder builder)
        {
            Profile = builder.Profile;
            Ui = builder.Ui;
            Context = builder.ContextValue;
            _surface = builder.SurfaceValue;
            _modules = builder.Modules.ToList();
            Protector = builder.ProtectorValue ?? new DpapiProtector(Profile.ProductId + ".settings.v1");
            UiIds.Prefix = Profile.AutomationPrefix;
            ChatTheme.HostPrefersDark = builder.HostThemeValue;
            _hostLanguage = builder.HostLanguageValue;

            Paths = ChatPaths.ForLocalAppData(builder.LocalAppDataValue, Profile.ProductId);
            Paths.EnsureCreated();
#if NIC_ENGINES
            // The user's engines.json adds CLI engines; their names are needed from the first screen on.
            NetIntelligentChat.Core.Acp.CliCatalog.Reload(Paths);
#endif
            Redactor = new SecretRedactor();
            Log = new FileLog(Paths.Logs, Redactor);
            Store = new ChatSettingsStore(Paths.SettingsFile, Protector, builder.DefaultsValue);
            Settings = Store.Load();
            ApplyLanguage();

            Mode = new WriteModeSwitch(Settings.DefaultWriteMode);
            Tools = builder.ToolsFactory(new ChatHostServices
            {
                Confirmations = this,
                Mode = Mode,
                Log = Log.Write,
                Ui = Ui,
                Paths = Paths,
                Profile = Profile,
                IsToolGroupEnabled = id => Settings.IsToolGroupEnabled(Profile, id),
                FilePolicy = () =>
                {
                    if (!Settings.Files.Enabled)
                        return null;
                    var policy = new FolderPolicy(Settings.Files.Folders, Paths.Protected);
                    return policy.HasFolders ? policy : null;
                },
            });

            Ui.ShutdownStarted += (s, e) => Dispose();
            Log.Write("host-started", new
            {
                Profile.Version,
                product = Profile.ProductId,
                context = Context.Name,
                engine = Settings.EngineId,
                allowed = Settings.IsDatabaseAllowed(Context.Name),
                modules = _modules.Select(m => m.Id).ToArray(),
            });
        }

        public ChatProfile Profile { get; }
        public Dispatcher Ui { get; }
        public ChatContext Context { get; }
        public ChatPaths Paths { get; }
        public ISecretProtector Protector { get; }
        public ChatSettingsStore Store { get; }
        public SecretRedactor Redactor { get; }
        public FileLog Log { get; }
        public ChatSettings Settings { get; private set; }
        public WriteModeSwitch Mode { get; }

        /// <summary>Инструменты приложения: всегда первые в наборе агента.</summary>
        public IMcpToolProvider Tools { get; }

        public string Title => Profile.Title;

        public event EventHandler SettingsChanged;

        /// <summary>Выбор усилия рассуждения изменился без смены остальных настроек (кнопкой в окне чата или потому, что провайдер его отклонил).</summary>
        public event EventHandler EffortChanged;

        /// <summary>Пункт «Без подтверждений» разрешён и хозяином, и пользователем.</summary>
        public bool UnattendedWritesAvailable => Profile.OfferUnattendedWrites && Settings.AllowUnattendedWrites;

        /// <summary>
        /// Выбирает язык интерфейса: явный выбор пользователя, иначе язык хозяина (клиент Pilot), иначе язык Windows. Вызывать в UI-потоке:
        /// язык хозяина и Windows читаются из потока интерфейса.
        /// </summary>
        public void ApplyLanguage()
        {
            string host = null;
            try
            {
                host = _hostLanguage?.Invoke();
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is NullReferenceException || ex is TypeLoadException || ex is IOException)
            {
                Log?.Write("host-language-failed", new { ex.Message });
            }
            var system = Loc.SystemLanguage();
            var code = LanguageCodes.Resolve(Settings.Language, host, system);
            Loc.Use(code);
            Log?.Write("language", new { setting = Settings.Language, host, system, used = code });
        }

        /// <summary>Подключён ли модуль с таким идентификатором (<see cref="ModuleIds"/>). От этого зависят разделы окна настроек.</summary>
        public bool HasModule(string id) => _modules.Any(m => m.Id == id);

        /// <summary>Подключённые модули приложения (источники инструментов), которые зарегистрировались к этому моменту. Пусто, если модуль «toolsources» не подключён.</summary>
        public IReadOnlyList<NetIntelligentChat.Core.Extensibility.IChatToolSource> ToolSources =>
            _modules.OfType<NetIntelligentChat.Core.Modules.ToolSourcesModule>().FirstOrDefault()?.Registry.Sources
            ?? (IReadOnlyList<NetIntelligentChat.Core.Extensibility.IChatToolSource>)new NetIntelligentChat.Core.Extensibility.IChatToolSource[0];

        /// <summary>Чат разрешён в текущем контексте приложения (база, модель) по списку в настройках.</summary>
        public bool ContextAllowed => Settings.IsDatabaseAllowed(Context.Name);

        /// <summary>История чатов по текущим настройкам: пустая, если пользователь её отключил.</summary>
        public IChatHistory History
        {
            get
            {
                lock (_gate)
                {
                    if (_history == null)
                    {
                        _history = Settings.SaveHistory
                            ? (IChatHistory)new ChatHistoryStore(Paths.Chats, Protector, Settings.HistoryMaxChats, Log.Write)
                            : new NullChatHistory();
                    }
                    return _history;
                }
            }
        }

        /// <summary>Подменяет историю чатов (для снимков интерфейса: чаты с заданным временем изменения).</summary>
        internal void UsePreviewHistory(IChatHistory history)
        {
            lock (_gate)
                _history = history;
        }

        /// <summary>Команды чата из подключённых модулей. Читаются при каждом сообщении, чтобы новый файл работал без перезапуска.</summary>
        public IReadOnlyList<SlashCommand> Commands() => _modules.OfType<ICommandModule>().SelectMany(m => m.Commands(Paths)).ToList();

        // ---- окно чата ----

        /// <summary>Открывает вкладку чата. Если вкладка уже открыта, вторую не создаёт, а делает открытую активной.</summary>
        public void OpenChat() => Ui.Invoke(() => ShowTab());

        /// <summary>Только в UI-потоке: показывает вкладку чата и возвращает её вид. Закрытую вкладку открывает с прежним видом (беседа сохраняется).</summary>
        private ChatView ShowTab()
        {
            if (_surface == null)
                throw new InvalidOperationException("Не задано место показа чата: вызовите ChatHostBuilder.Surface(...).");
            lock (_gate)
            {
                if (_view != null && TabIsOpen())
                {
                    try
                    {
                        _surface.Activate(Title);
                    }
                    catch (InvalidOperationException ex)
                    {
                        Log.Write("tab-activate-failed", new { ex.Message });
                    }
                    return _view;
                }

                if (_view == null)
                    _view = new ChatView(this);
                try
                {
                    _surface.Open(Title, _view);
                }
                catch (InvalidOperationException)
                {
                    // Элемент уже живёт в другом месте: берём новый вид, прежний завершится.
                    Log.Write("view-reopen-conflict", null);
                    _view.Dispose();
                    _view = new ChatView(this);
                    _surface.Open(Title, _view);
                }
                return _view;
            }
        }

        /// <summary>Есть ли уже вкладка с таким названием. Если приложение не ответило, считаем, что вкладки нет.</summary>
        private bool TabIsOpen()
        {
            try
            {
                return _surface.IsOpen(Title);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is NullReferenceException)
            {
                Log.Write("tab-titles-failed", new { ex.Message });
                return false;
            }
        }

        // ---- подтверждение записи: карточка в окне чата, независимо от агента ----

        public async Task<ConfirmationDecision> RequestAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation)
        {
            var view = await Ui.InvokeAsync(() => ShowTab()).Task.ConfigureAwait(false);
            return await view.RequestConfirmationAsync(request, timeout, cancellation).ConfigureAwait(false);
        }

        // ---- агент ----

        /// <summary>Создаёт соединение с агентом по текущим настройкам. Бросает <see cref="EngineConfigurationException"/> с текстом для пользователя.</summary>
        public IAgentConnection CreateConnection(IChatSink sink)
        {
            var settings = Settings.Clone();
            foreach (var provider in settings.Providers)
            {
                Redactor.Add(provider.ApiKey);
                foreach (var header in provider.Headers.Where(h => h.Secret))
                    Redactor.Add(header.Value);
            }
            foreach (var server in settings.McpServers)
            {
                foreach (var item in server.Headers.Concat(server.Environment).Where(h => h.Secret))
                    Redactor.Add(item.Value);
            }

            if (settings.EngineId == EngineIds.BuiltIn)
            {
                var tools = BuildBuiltInTools(settings, sink, out var capabilities);
                var prompt = ChatPrompts.System(Profile, settings.ExtraInstructions, capabilities);
                var providerId = settings.BuiltIn.Id;
                var model = settings.ModelId;
                return new BuiltInAgentConnection(Http(), settings.BuiltIn, model, prompt, tools, sink, Log.Write, Profile.ToolServerName,
                    effort: () => Settings.GetEffort(providerId, model),
                    autoApprove: () => Mode.AutoApprove,
                    effortDropped: () => SetEffort(providerId, model, ""));
            }

            var engine = _modules.OfType<IEngineModule>().FirstOrDefault(m => m.Handles(settings.EngineId));
            if (engine == null)
                throw new EngineConfigurationException(Loc.F("Engine “{0}” is unavailable: this chat build has no external engines module. Choose the built-in agent in Settings.", EngineIds.DisplayName(settings.EngineId)));
            return engine.CreateConnection(new EngineModuleContext
            {
                Profile = Profile,
                Settings = settings,
                Paths = Paths,
                Sink = sink,
                Log = Log.Write,
                Redactor = Redactor,
                SystemPrompt = ChatPrompts.System(Profile, settings.ExtraInstructions),
                HostTools = Tools,
                Version = Profile.Version,
            });
        }

        /// <summary>
        /// Набор инструментов встроенного агента: инструменты приложения всегда первые, затем то, что добавили подключённые модули
        /// (файлы, сеть, расширения). Внешние движки получают только инструменты приложения (через мост).
        /// </summary>
        private IMcpToolProvider BuildBuiltInTools(ChatSettings settings, IChatSink sink, out PromptCapabilities capabilities)
        {
            capabilities = new PromptCapabilities();
            var providers = new List<IMcpToolProvider> { Tools };
            var owned = new List<IMcpToolProvider>();
            var dataSets = HasModule(ModuleIds.DataSets) ? new NetIntelligentChat.Core.Data.DataSetStore() : null;
            var context = new ToolModuleContext
            {
                Settings = settings,
                Paths = Paths,
                Confirmations = this,
                Mode = Mode,
                Log = Log.Write,
                Sink = sink,
                Http = Http,
                HttpNoRedirect = NoRedirectHttp,
                Providers = providers,
                Owned = owned,
                Capabilities = capabilities,
                DataSets = dataSets,
            };
            foreach (var module in _modules.OfType<IToolModule>())
                module.ContributeTools(context);
            return providers.Count == 1 && dataSets == null ? Tools : new CompositeToolProvider(providers, owned, dataSets);
        }

        /// <summary>Список моделей провайдера (GET /models). Результат сохраняется в настройках как кэш для выпадающего списка.</summary>
        public async Task<List<string>> RefreshModelsAsync(string providerId, CancellationToken cancellation)
        {
            var provider = Settings.Providers.FirstOrDefault(p => p.Id == providerId) ?? Settings.BuiltIn;
            using (var http = HttpClients.Create(Log.Write))
            {
                var models = await new OpenAiChatClient(http, provider).ListModelsAsync(cancellation).ConfigureAwait(false);
                var updated = Settings.Clone();
                var target = updated.Providers.FirstOrDefault(p => p.Id == provider.Id);
                if (target != null)
                {
                    target.Models = models;
                    Store.Save(updated);
                    Settings = updated;
                }
                return models;
            }
        }

        /// <summary>Общий HttpClient встроенного агента; пересоздаётся после смены настроек.</summary>
        private HttpClient Http()
        {
            lock (_gate)
                return _http ?? (_http = HttpClients.Create(Log.Write));
        }

        /// <summary>Клиент без автоматических перенаправлений: сеть и расширения проверяют каждый переход сами.</summary>
        private HttpClient NoRedirectHttp()
        {
            lock (_gate)
                return _httpNoRedirect ?? (_httpNoRedirect = HttpClients.Create(Log.Write, followRedirects: false));
        }

        /// <summary>Клиент для проверки подключения в окне настроек: отдельный, чтобы не зависеть от состояния чата.</summary>
        public HttpClient CreateHttpClient() => HttpClients.Create(Log.Write);

        /// <summary>Меняет только оформление: настройки сохраняются, но чат не перезапускается и беседа не прерывается.</summary>
        public void SetTheme(string mode)
        {
            var updated = Settings.Clone();
            updated.Theme = ThemeModes.Normalize(mode);
            Store.Save(updated);
            Settings = updated;
            ChatTheme.Apply(updated.Theme);
        }

        /// <summary>
        /// Запоминает усилие рассуждения для модели. Чат не перезапускается и беседа не прерывается: следующий запрос уйдёт с новым значением.
        /// Можно вызывать из любого потока.
        /// </summary>
        public void SetEffort(string providerId, string model, string effort)
        {
            ChatSettings updated;
            lock (_gate)
            {
                updated = Settings.Clone();
                updated.SetEffort(providerId, model, effort);
                Store.Save(updated);
                Settings = updated;
            }
            Log.Write("effort", new { model, effort = ReasoningEffort.Normalize(effort) });
            EffortChanged?.Invoke(this, EventArgs.Empty);
        }

        public void ApplySettings(ChatSettings settings)
        {
            Store.Save(settings);
            var previous = Settings;
            Settings = settings;
            lock (_gate)
            {
                // Идущий ответ ещё пользуется старыми клиентами: закрывать их сразу нельзя (запрос оборвался бы ложной ошибкой), их закроют позже.
                RetireLater(_http);
                _http = null;
                RetireLater(_httpNoRedirect);
                _httpNoRedirect = null;
                if (previous == null || previous.SaveHistory != settings.SaveHistory || previous.HistoryMaxChats != settings.HistoryMaxChats)
                    _history = null;
            }
            Log.Write("settings-saved", new { engine = settings.EngineId, model = settings.ModelId, allowed = settings.AllowedDatabases });
            if (!UnattendedWritesAvailable && Mode.Level == AccessLevel.Auto)
                Mode.Set(AccessLevel.Ask); // разрешение сняли: запись без карточек сразу выключается
            ApplyLanguage();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        private static void RetireLater(HttpClient client)
        {
            if (client == null)
                return;
            Task.Delay(TimeSpan.FromMinutes(5)).ContinueWith(_ =>
            {
                try
                {
                    client.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    // Уже закрыт.
                }
            });
        }

        /// <summary>Останавливает чат: закрывает вид, модули с ресурсами (канал внешних движков) и сетевые клиенты. Вызывается и при закрытии приложения.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_stopped)
                    return;
                _stopped = true;
            }
            Log.Write("host-stopping", null);
            ChatView view;
            lock (_gate)
            {
                view = _view;
                _view = null;
            }
            try
            {
                view?.Dispose();
            }
            catch (Exception ex)
            {
                Log.Write("shutdown-error", ex.GetType().Name + ": " + ex.Message);
            }
            foreach (var module in _modules.OfType<IDisposable>())
            {
                try
                {
                    module.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Write("shutdown-error", ex.GetType().Name + ": " + ex.Message);
                }
            }
            _http?.Dispose();
            _httpNoRedirect?.Dispose();
        }

        /// <summary>Пишет причину сбоя запуска рядом с настройками: сбой чата не должен мешать запуску приложения.</summary>
        public static void TryWriteStartupFailure(string productId, Exception ex)
        {
            try
            {
                var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), productId);
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "startup-failure.txt"), DateTime.Now.ToString("s") + " " + ex + Environment.NewLine);
            }
            catch (Exception)
            {
                // Писать некуда: молча продолжаем.
            }
        }
    }
}
