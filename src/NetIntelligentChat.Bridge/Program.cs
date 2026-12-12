using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Mcp;

namespace NetIntelligentChat.Bridge
{
    /// <summary>
    /// MCP over stdio for the engine agent; talks to the host application through the module's named pipe.
    /// Takes the pipe name and the secret only from the environment variables NIC_BRIDGE_PIPE and NIC_BRIDGE_SECRET: the application's login and password are not here.
    /// If the host is closed, the bridge does not crash: the agent gets the error -32001 with a clear text.
    /// </summary>
    internal static class Program
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private static int Main()
        {
            Console.OutputEncoding = Utf8; // stderr goes into the agent's log
            var pipeName = Environment.GetEnvironmentVariable("NIC_BRIDGE_PIPE");
            var secret = Environment.GetEnvironmentVariable("NIC_BRIDGE_SECRET");
            if (string.IsNullOrEmpty(pipeName) || string.IsNullOrEmpty(secret))
            {
                Console.Error.WriteLine("nic-bridge: NIC_BRIDGE_PIPE and NIC_BRIDGE_SECRET are not set");
                return 2;
            }

            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                pipe.Connect(3000);
            }
            catch (TimeoutException)
            {
                Console.Error.WriteLine("nic-bridge: the pipe was not found, the application is not running or the chat is not loaded in it");
                return 3;
            }

            var hostReader = new StreamReader(pipe, Utf8);
            var hostWriter = new StreamWriter(pipe, Utf8) { AutoFlush = true, NewLine = "\n" };
            if (!PipeHandshake.ClientAsync(hostReader, hostWriter, secret).GetAwaiter().GetResult())
            {
                Console.Error.WriteLine("nic-bridge: the module rejected the session secret");
                return 4;
            }

            var agentOutput = new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true, NewLine = "\n" };
            var agentInput = new StreamReader(Console.OpenStandardInput(), Utf8);
            var relay = new BridgeRelay(agentInput, agentOutput, hostReader, hostWriter, line => Console.Error.WriteLine("nic-bridge: " + line));
            relay.RunAsync().GetAwaiter().GetResult();
            return 0;
        }
    }
}
