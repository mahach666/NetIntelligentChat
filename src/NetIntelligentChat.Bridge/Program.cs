using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Mcp;

namespace NetIntelligentChat.Bridge
{
    /// <summary>
    /// MCP по stdio для агента-движка; к клиенту Pilot ходит по именованному каналу модуля.
    /// Имя канала и секрет берёт только из переменных окружения NIC_BRIDGE_PIPE и NIC_BRIDGE_SECRET: логина и пароля приложения здесь нет.
    /// Если клиент закрыт, мост не падает: агент получает ошибку -32001 с понятным текстом.
    /// </summary>
    internal static class Program
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private static int Main()
        {
            Console.OutputEncoding = Utf8; // stderr попадает в журнал агента
            var pipeName = Environment.GetEnvironmentVariable("NIC_BRIDGE_PIPE");
            var secret = Environment.GetEnvironmentVariable("NIC_BRIDGE_SECRET");
            if (string.IsNullOrEmpty(pipeName) || string.IsNullOrEmpty(secret))
            {
                Console.Error.WriteLine("nic-bridge: не заданы NIC_BRIDGE_PIPE и NIC_BRIDGE_SECRET");
                return 2;
            }

            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                pipe.Connect(3000);
            }
            catch (TimeoutException)
            {
                Console.Error.WriteLine("nic-bridge: канал не найден, приложение не запущено или чат в нём не загружен");
                return 3;
            }

            var hostReader = new StreamReader(pipe, Utf8);
            var hostWriter = new StreamWriter(pipe, Utf8) { AutoFlush = true, NewLine = "\n" };
            if (!PipeHandshake.ClientAsync(hostReader, hostWriter, secret).GetAwaiter().GetResult())
            {
                Console.Error.WriteLine("nic-bridge: модуль отклонил секрет сессии");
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
