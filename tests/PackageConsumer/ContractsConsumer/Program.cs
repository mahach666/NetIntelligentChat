using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;

namespace ContractsConsumer
{
    internal sealed class ClashTools : IChatToolSource
    {
        public string Id => "clash";
        public string Title => "Clashes";
        public string Description => "Results of the clash check.";

        public void DescribeTools(IChatToolBuilder tools) => tools
            .Read("list", "The list of clashes", ToolArgs.Schema(new JObject { ["limit"] = ToolArgs.Num("How many") }),
                (args, ct) => Task.FromResult<object>(new { Count = ToolArgs.Int(args, "limit", 10, 1, 50), When = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc) }))
            .Write("resolve", "Marks a clash as resolved", ToolArgs.Schema(new JObject { ["id"] = ToolArgs.Str("The number") }, "id"),
                args => new ConfirmationRequest { Title = "mark as resolved", Lines = new[] { ToolArgs.Required(args, "id") }, AlwaysAsk = true },
                (args, ct) => HostCalls.RunAsync(state => (string)state + ToolArgs.Required(args, "id"), ct));
    }

    internal static class Program
    {
        /// <summary>
        /// Plays the chat: sends every request of the protocol to the module. Every Newtonsoft.Json member the contract files use is bound on the way,
        /// so a member that the copy at run time does not have ends in an exception here and not in a user's application.
        /// </summary>
        private static int Main()
        {
            Require(ChatToolSources.Register(new ClashTools()), "the source was not registered");
            var table = (ConcurrentDictionary<string, Func<string, CancellationToken, Task<string>>>)AppDomain.CurrentDomain.GetData("NetIntelligentChat.ToolSources.v1");
            var handler = table["clash"];

            Require(Ask(handler, "{\"op\":\"describe\"}").Contains("\"title\":\"Clashes\""), "describe");
            Require(Ask(handler, "{\"op\":\"tools\"}").Contains("\"name\":\"resolve\""), "tools");
            Require(Ask(handler, "{\"op\":\"confirm\",\"tool\":\"resolve\",\"arguments\":{\"id\":\"C-1\"}}") ==
                    "{\"title\":\"mark as resolved\",\"lines\":[\"C-1\"],\"always\":true}", "confirm");
            Require(Ask(handler, "{\"op\":\"call\",\"tool\":\"list\",\"arguments\":{\"limit\":3}}") == "{\"json\":{\"count\":3,\"when\":\"2026-01-02T03:04:05Z\"}}", "call");
            Require(Ask(handler, "{\"op\":\"call\",\"tool\":\"resolve\",\"arguments\":{\"id\":\"C-1\"}}").Contains("\"failure\""), "a host call without a host");

            var hosts = new ConcurrentDictionary<string, Func<Func<object, object>, string, CancellationToken, Task<object>>>();
            hosts["token"] = (action, options, ct) => Task.FromResult(action("host:"));
            AppDomain.CurrentDomain.SetData("NetIntelligentChat.HostCalls.v1", hosts);
            Require(Ask(handler, "{\"op\":\"call\",\"tool\":\"resolve\",\"arguments\":{\"id\":\"C-1\"},\"host\":\"token\"}") == "{\"text\":\"host:C-1\"}", "a host call");

            Require(ChatToolSources.Unregister("clash"), "the source was not removed");
            var json = System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(JsonConvert).Assembly.Location).FileVersion;
            Console.WriteLine("CONTRACTS OK, Newtonsoft.Json " + json);
            return 0;
        }

        private static string Ask(Func<string, CancellationToken, Task<string>> handler, string request) => handler(request, CancellationToken.None).GetAwaiter().GetResult();

        private static void Require(bool condition, string what)
        {
            if (!condition)
                throw new InvalidOperationException("Wrong answer: " + what);
        }
    }
}
