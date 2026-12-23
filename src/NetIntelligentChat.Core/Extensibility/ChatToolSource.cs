using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;

namespace NetIntelligentChat.Core.Extensibility
{
    /// <summary>
    /// A tool source: a pluggable module of the host application (another host module, a Revit plugin, your own component) gives the chat
    /// its functions. This is the path for trusted code inside the application's process; services and programs in other languages connect
    /// as MCP servers (the Extensions tab in the chat settings).
    /// <code>
    /// public sealed class ClashTools : IChatToolSource
    /// {
    ///     public string Id => "clash";
    ///     public string Title => "Clashes";
    ///     public string Description => "Results of the clash check in the model.";
    ///     public void DescribeTools(IChatToolBuilder tools) => tools
    ///         .Read("list", "List of clashes", ToolArgs.Schema(new JObject()), (args, ct) => Task.FromResult&lt;object&gt;(Load()))
    ///         .Write("resolve", "Marks a clash as resolved", ToolArgs.Schema(new JObject { ["id"] = ToolArgs.Str("Number") }, "id"),
    ///                args => new ConfirmationRequest { Title = "mark as resolved", Lines = new[] { (string)args["id"] } },
    ///                (args, ct) => Task.FromResult&lt;object&gt;(Resolve((string)args["id"])));
    /// }
    /// // when the module starts:
    /// ChatToolSources.Register(new ClashTools());
    /// </code>
    /// The chat calls <see cref="DescribeTools"/> when it creates each conversation (from a background thread, without touching the UI thread; the method must
    /// be fast and give the same tool set), so tools can be built from the module's current state.
    /// The tools themselves are also called from a background thread. What needs the application's own thread (the host SDK, the Revit API) goes there through
    /// <see cref="HostCalls"/> if the application's chat offers it; otherwise the module moves it there itself.
    /// The module and the chat do not have to share an assembly: they exchange only JSON strings through <see cref="SharedToolSources"/>, so the order
    /// in which modules load does not matter, and the module works even where there is no chat.
    /// </summary>
    public interface IChatToolSource
    {
        /// <summary>
        /// A short identifier: lowercase Latin letters, digits and "-", starts with a letter, 2–20 characters. It is also the prefix of the tool names:
        /// the tool "list" of the source "clash" is seen by the model as "clash_list", so foreign tools do not override the application's tools.
        /// </summary>
        string Id { get; }

        /// <summary>The name for the settings and the confirmation cards ("Clashes").</summary>
        string Title { get; }

        /// <summary>What the module gives and what data from it goes to the model: shown to the user in the settings and put into the system prompt (up to 300 characters).</summary>
        string Description { get; }

        /// <summary>Declares the tools. Called when a conversation is created, while the user has the source switched on in the settings.</summary>
        void DescribeTools(IChatToolBuilder tools);
    }

    /// <summary>
    /// A declaration of a source's tools. It is built so that a write tool cannot be declared without a confirmation card:
    /// it is hidden in Read only mode, and in write mode it runs only after the user has confirmed <c>confirm</c>.
    /// </summary>
    public interface IChatToolBuilder
    {
        /// <summary>
        /// A read-only tool. <paramref name="name"/>: Latin letters, digits, "_" and "-", up to 40 characters.
        /// <paramref name="run"/> returns a string or an object (it is serialized to JSON); throw an error for the model as <see cref="Tools.ToolFailure"/>.
        /// </summary>
        IChatToolBuilder Read(string name, string description, JObject schema, Func<JObject, CancellationToken, Task<object>> run);

        /// <summary>
        /// A write tool: <paramref name="confirm"/> describes what is proposed; the chat shows a "Confirm / Decline" card
        /// and calls <paramref name="run"/> only after the confirmation.
        /// </summary>
        IChatToolBuilder Write(string name, string description, JObject schema, Func<JObject, ConfirmationRequest> confirm,
            Func<JObject, CancellationToken, Task<object>> run);

        /// <summary>
        /// The same for a card that has to be prepared first, for example with <see cref="HostCalls"/> to look up what the change will touch.
        /// <paramref name="confirm"/> must not change anything: the user has not agreed yet.
        /// </summary>
        IChatToolBuilder Write(string name, string description, JObject schema, Func<JObject, CancellationToken, Task<ConfirmationRequest>> confirm,
            Func<JObject, CancellationToken, Task<object>> run);
    }
}
