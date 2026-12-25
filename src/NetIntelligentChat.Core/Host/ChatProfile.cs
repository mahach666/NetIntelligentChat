using System;
using System.Collections.Generic;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Host
{
    /// <summary>
    /// Description of the application the chat is embedded in: name, data folder, window texts and prompt. Everything that distinguishes one project from another
    /// and is not about tools is set here; the shared chat code knows nothing about Pilot, Revit or other hosts.
    /// </summary>
    public sealed class ChatProfile
    {
        /// <summary>Name of the data folder in %LocalAppData% (settings, history, logs). Every host has its own.</summary>
        public string ProductId { get; set; } = "NetIntelligentChat";

        /// <summary>Name of the application for texts ("in Pilot", "in Revit").</summary>
        public string AppName { get; set; } = "the application";

        /// <summary>Title of the chat tab or window.</summary>
        public string Title { get; set; } = "AI chat";

        public string Version { get; set; } = "0.1.0";

        /// <summary>Name of the application's tool set for external engines and MCP ("pilot"): the tools are visible as pilot_search_objects.</summary>
        public string ToolServerName { get; set; } = "app";

        /// <summary>The host already exposes Code Mode to ACP. Keep its script tools directly callable in OpenCode.</summary>
        public bool ProvidesExternalCodeMode { get; set; }

        /// <summary>Prefix of UI Automation identifiers: auto-tests find the window's elements by them ("PilotChat" gives PilotChatSend).</summary>
        public string AutomationPrefix { get; set; } = "NetChat";

        /// <summary>Start of the host's environment variable names that must not be handed to an external engine (logins, secrets), for example "PILOT_".</summary>
        public IReadOnlyList<string> SecretEnvironmentPrefixes { get; set; } = new string[0];

        /// <summary>The part of the system prompt about the application itself and its tools. Empty: a short generic introduction.</summary>
        public string SystemPrompt { get; set; }

        /// <summary>Window texts: the welcome, hints, explanations about the application's data.</summary>
        public ChatBranding Branding { get; set; } = new ChatBranding();

        /// <summary>Show the Read / Write switch. A host without write tools turns it off.</summary>
        public bool ShowWriteToggle { get; set; } = true;

        /// <summary>
        /// Offer the user the "No confirmations" mode (writes without cards). Even with true the item appears only after the checkbox in the settings
        /// ("Allow the No confirmations mode"); a host whose data must not change without asking leaves false.
        /// </summary>
        public bool OfferUnattendedWrites { get; set; }

        /// <summary>
        /// In this application <c>#392205</c> is the id of an element: a confirmation card shows no colour swatch for <c>#</c> with decimal digits only.
        /// A colour made of decimal digits is then written with its alpha: <c>#FF000000</c> for black.
        /// </summary>
        public bool HashNumbersAreIds { get; set; }

        /// <summary>Show the theme icon in the header. A host with its own theme turns it off.</summary>
        public bool ShowThemeToggle { get; set; } = true;

        /// <summary>
        /// Groups of the application's tools that the user switches on and off with checkboxes in the settings (the Access tab).
        /// The host decides which of its tools belong to which group: the tool factory asks
        /// <c>IsToolGroupEnabled</c> of the host services by the group id.
        /// </summary>
        public IReadOnlyList<ChatToolGroup> ToolGroups { get; set; } = new ChatToolGroup[0];
    }

    /// <summary>A group of the application's tools with a checkbox in the settings.</summary>
    public sealed class ChatToolGroup
    {
        public ChatToolGroup(string id, string title, string hint = null, bool enabledByDefault = true)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            _title = title ?? id;
            _hint = hint;
            EnabledByDefault = enabledByDefault;
        }

        private readonly string _title;
        private readonly string _hint;

        public string Id { get; }

        /// <summary>Checkbox caption: short, up to 80 characters (a long text does not wrap in a checkbox). Translated into the interface language when read (the host writes it in English and registers translations with <c>Loc.Register</c>).</summary>
        public string Title => Loc.T(_title);

        /// <summary>Hint under the checkbox: what is included and what it risks. Translated when read.</summary>
        public string Hint => _hint == null ? null : Loc.T(_hint);

        public bool EnabledByDefault { get; }
    }

    /// <summary>Chat window texts that depend on the application. The defaults suit any host.</summary>
    public sealed class ChatBranding
    {
        public string InputPlaceholder { get => Loc.T(_inputPlaceholder); set => _inputPlaceholder = value; }
        private string _inputPlaceholder = Loc.K("Ask the agent…");

        /// <summary>Whose theme the "auto" mode follows ("Like Windows", "Like Pilot"). A host that reports its own theme (ChatHostBuilder.HostTheme) sets its name here.</summary>
        public string ThemeFollowName { get; set; } = "Windows";

        /// <summary>Whose language the "Like …" mode in the language settings follows ("Windows", "Pilot"). A host that reports its own language (ChatHostBuilder.HostLanguage) sets its name here.</summary>
        public string LanguageFollowName { get; set; } = "Windows";

        public string WelcomeTitle { get => Loc.T(_welcomeTitle); set => _welcomeTitle = value; }
        private string _welcomeTitle = Loc.K("How can I help?");

        public string WelcomeSubtitle { get => Loc.T(_welcomeSubtitle); set => _welcomeSubtitle = value; }
        private string _welcomeSubtitle = Loc.K("The agent works on your behalf and sees only what is available to you.");

        /// <summary>Name of the context in the badge and the welcome: "Database" for Pilot, "Model" for Revit.</summary>
        public string ContextLabel { get => Loc.T(_contextLabel); set => _contextLabel = value; }
        private string _contextLabel = Loc.K("Context");

        /// <summary>Badge text while the context name is unknown ("Pilot database").</summary>
        public string ContextFallback { get => Loc.T(_contextFallback); set => _contextFallback = value; }
        private string _contextFallback = Loc.K("context");

        /// <summary>First word of the access button under the input box: what the agent always sees ("Pilot" gives "Pilot · files · web").</summary>
        public string AccessHostName { get => Loc.T(_accessHostName); set => _accessHostName = value; }
        private string _accessHostName = Loc.K("Application");

        /// <summary>First line of the access button's tooltip.</summary>
        public string AccessHostLine { get => Loc.T(_accessHostLine); set => _accessHostLine = value; }
        private string _accessHostLine = Loc.K("The agent sees the application data on behalf of the signed-in user.");

        /// <summary>Notice shown when writing is switched on.</summary>
        public string WriteOnNotice { get => Loc.T(_writeOnNotice); set => _writeOnNotice = value; }
        private string _writeOnNotice = Loc.K("Writing is on: the agent can change data. Every change is confirmed with a card.");

        /// <summary>Notice shown when writing is switched off.</summary>
        public string WriteOffNotice { get => Loc.T(_writeOffNotice); set => _writeOffNotice = value; }
        private string _writeOffNotice = Loc.K("“Read only” mode: the agent has no write tools.");

        /// <summary>The sentence about writing under the welcome.</summary>
        public string WriteConfirmationNote { get => Loc.T(_writeConfirmationNote); set => _writeConfirmationNote = value; }
        private string _writeConfirmationNote = Loc.K("Any write happens only after your confirmation.");

        /// <summary>Caption of the "where the chat is allowed" field in the general settings.</summary>
        public string AllowedContextLabel { get => Loc.T(_allowedContextLabel); set => _allowedContextLabel = value; }
        private string _allowedContextLabel = Loc.K("Where the chat is allowed (names separated by commas; empty: everywhere)");

        /// <summary>The built-in agent's row in the engine list.</summary>
        public string BuiltInEngineLabel { get => Loc.T(_builtInEngineLabel); set => _builtInEngineLabel = value; }
        private string _builtInEngineLabel = Loc.K("Built-in agent (inside the application, no external programs)");

        /// <summary>Message when the context is not in the allowed list. {0}: the context name, {1}: the allowed list.</summary>
        public string ContextDisabledFormat { get => Loc.T(_contextDisabledFormat); set => _contextDisabledFormat = value; }
        private string _contextDisabledFormat = Loc.K("The chat is disabled for “{0}”. Allowed: {1}.");

        /// <summary>Four suggestion cards on the welcome. An empty list: no cards.</summary>
        public IReadOnlyList<ChatSuggestion> Suggestions { get; set; } = new ChatSuggestion[0];
    }

    /// <summary>A suggestion card on the welcome: title, explanation and request text.</summary>
    public sealed class ChatSuggestion
    {
        public ChatSuggestion(string title, string subtitle, string prompt, bool sendNow)
        {
            _title = title ?? throw new ArgumentNullException(nameof(title));
            _subtitle = subtitle;
            _prompt = prompt ?? title;
            SendNow = sendNow;
        }

        // The host's texts are translated when shown: a host that supports other languages adds translations with Loc.Register.
        private readonly string _title;
        private readonly string _subtitle;
        private readonly string _prompt;

        public string Title => Loc.T(_title);
        public string Subtitle => _subtitle == null ? null : Loc.T(_subtitle);

        /// <summary>The text that goes into the input box.</summary>
        public string Prompt => Loc.T(_prompt);

        /// <summary>true: the request is sent at once; false: it stays in the input box so that the user can finish it.</summary>
        public bool SendNow { get; }
    }

    /// <summary>The context the host works in now: a Pilot database, a Revit model. Shown in the header; the chat's permission depends on it.</summary>
    public sealed class ChatContext
    {
        public static ChatContext None { get; } = new ChatContext(null, null);

        public ChatContext(string name, string details)
        {
            Name = name;
            Details = details;
        }

        public string Name { get; }

        /// <summary>Explanation for the tooltip: a server, a file path.</summary>
        public string Details { get; }
    }
}
