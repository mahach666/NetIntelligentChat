using System;
using NetIntelligentChat.Core.Extensibility;

namespace StubModule
{
    /// <summary>A tool source that belongs to this assembly; the test says what it declares.</summary>
    public sealed class StubSource : IChatToolSource
    {
        private readonly Action<IChatToolBuilder> _describe;

        public StubSource(string id, Action<IChatToolBuilder> describe)
        {
            Id = id;
            _describe = describe;
        }

        public string Id { get; }
        public string Title { get; set; } = "Stub";
        public string Description { get; set; } = "A module of another assembly.";
        public void DescribeTools(IChatToolBuilder tools) => _describe(tools);
    }
}
