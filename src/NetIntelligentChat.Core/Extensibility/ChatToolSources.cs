namespace NetIntelligentChat.Core.Extensibility
{
    /// <summary>
    /// A short path for the application's modules: <c>ChatToolSources.Register(new MyTools());</c> when the module starts.
    /// Works in any module load order and when the application has no chat (the registration simply waits for nobody).
    /// The source becomes visible to the chat through <see cref="SharedToolSources"/>: without a shared assembly, only JSON strings.
    /// </summary>
    public static class ChatToolSources
    {
        /// <summary>Registers (or replaces) a source. The user switches it on in the chat settings.</summary>
        /// <exception cref="System.ArgumentException">An invalid identifier or no title.</exception>
        public static void Register(IChatToolSource source) => SharedToolSources.Publish(source);

        /// <summary>Removes a source (the module is unloaded). false: there was no such source.</summary>
        public static bool Unregister(string id) => SharedToolSources.Unpublish(id);
    }
}
