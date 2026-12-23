namespace NetIntelligentChat.Core.Extensibility
{
    /// <summary>
    /// A short path for the application's modules: <c>ChatToolSources.Register(new MyTools());</c> when the module starts.
    /// Works in any module load order and when the application has no chat (the registration simply waits for nobody).
    /// The source becomes visible to the chat through <see cref="SharedToolSources"/>: without a shared assembly, only JSON strings.
    /// </summary>
    public static class ChatToolSources
    {
        /// <summary>
        /// Registers a source, or replaces the one the same assembly registered before. The user switches it on in the chat settings.
        /// false: another module already uses this identifier, the source is not registered; choose a more specific identifier.
        /// </summary>
        /// <exception cref="System.ArgumentException">An invalid identifier or no title.</exception>
        public static bool Register(IChatToolSource source) => SharedToolSources.Publish(source);

        /// <summary>Removes a source (the module is unloaded). false: there was no such source, or it belongs to another module.</summary>
        public static bool Unregister(string id) => SharedToolSources.Unpublish(id);
    }
}
