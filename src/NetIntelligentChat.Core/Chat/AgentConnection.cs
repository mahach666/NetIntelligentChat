using System;
using System.Threading;
using System.Threading.Tasks;

namespace NetIntelligentChat.Core.Chat
{
    /// <summary>An agent error with a text for the user. Fatal: the connection to the agent is lost, the next message has to open it again.</summary>
    public sealed class AgentException : Exception
    {
        public AgentException(string message, bool fatal = false, Exception inner = null, int statusCode = 0) : base(message, inner)
        {
            Fatal = fatal;
            StatusCode = statusCode;
        }

        public bool Fatal { get; }

        /// <summary>HTTP status code of the provider's response when the error came from it (0: the error is not from a response).</summary>
        public int StatusCode { get; }
    }

    /// <summary>
    /// The agent the chat talks to. The built-in agent lives inside the host process; external engines (OpenCode, Goose, your own)
    /// connect over ACP. The chat does not depend on the kind of agent: events and questions go through <see cref="IChatSink"/>.
    /// </summary>
    public interface IAgentConnection : IDisposable
    {
        string DisplayName { get; }

        /// <summary>The agent is ready for messages: the built-in one is configured, an external one is running and holds a session.</summary>
        bool IsStarted { get; }

        /// <summary>Preparation: starts and initializes an external engine, checks the settings of the built-in one. Throws <see cref="AgentException"/>.</summary>
        Task StartAsync(CancellationToken cancellation);

        /// <summary>One turn of the conversation. Returns the stop reason: end_turn, cancelled, max_turn_requests, refusal, max_tokens.</summary>
        Task<string> PromptAsync(string text, CancellationToken cancellation);

        /// <summary>Asks the agent to interrupt the current turn. The turn itself ends with cancelled.</summary>
        void Cancel();

        /// <summary>Closes the connection. The next <see cref="StartAsync"/> starts the conversation anew; <see cref="ChatSession.Earlier"/> tells it what was said before.</summary>
        void Stop();

        /// <summary>The last diagnostic lines (stderr of an external engine). Empty for the built-in agent.</summary>
        string Diagnostics();
    }

    /// <summary>An agent whose start may have to wait for the user (a login page in the browser). The time limit of the start does not run meanwhile.</summary>
    public interface IWaitsForUser
    {
        /// <summary>true: the wait begins; false: it is over. Raised only while <see cref="IAgentConnection.StartAsync"/> runs; the agent limits the wait itself.</summary>
        event Action<bool> WaitingForUser;
    }
}

namespace NetIntelligentChat.Core.Chat
{
    /// <summary>An agent whose conversation can be saved and continued after the host restarts (the built-in one).</summary>
    public interface IRestorableAgent
    {
        /// <summary>A copy of the message history in the OpenAI format.</summary>
        Newtonsoft.Json.Linq.JArray ExportHistory();

        /// <summary>Loads the history before the first message. The previous history is replaced.</summary>
        void RestoreHistory(Newtonsoft.Json.Linq.JArray history);
    }
}
