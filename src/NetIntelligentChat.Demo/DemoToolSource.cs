using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Demo
{
    /// <summary>
    /// A sample of a "plugged-in module": another component of the application gives the chat its tools through <see cref="IChatToolSource"/>.
    /// It registers with one line at startup (see Program.cs); it has to be switched on in the chat settings ("Access → Connected modules").
    /// </summary>
    internal sealed class DemoToolSource : IChatToolSource
    {
        private readonly List<string> _memory = new List<string>();

        public string Id => "calc";

        public string Title => "Calculator";

        public string Description => "Adds numbers and remembers the results. It is here to show how someone else's module is plugged in.";

        public void DescribeTools(IChatToolBuilder tools)
        {
            tools
                .Read("sum", "The sum of two numbers.",
                    ToolArgs.Schema(new JObject { ["a"] = ToolArgs.Num("The first number"), ["b"] = ToolArgs.Num("The second number") }, "a", "b"),
                    (args, ct) => Task.FromResult<object>(new { sum = ToolArgs.Int(args, "a", 0, int.MinValue, int.MaxValue) + ToolArgs.Int(args, "b", 0, int.MinValue, int.MaxValue) }))
                .Read("recall", "What the module remembered earlier.", ToolArgs.Schema(new JObject()),
                    (args, ct) => Task.FromResult<object>(_memory.ToArray()))
                .Write("remember", "Remembers a text in the module.",
                    ToolArgs.Schema(new JObject { ["text"] = ToolArgs.Str("What to remember") }, "text"),
                    args => new ConfirmationRequest { Title = "remember", Lines = new[] { ToolArgs.Required(args, "text") } },
                    (args, ct) =>
                    {
                        _memory.Add(ToolArgs.Required(args, "text"));
                        return Task.FromResult<object>(new { ok = true, total = _memory.Count });
                    });
        }
    }
}
