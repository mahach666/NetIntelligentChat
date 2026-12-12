using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using NetIntelligentChat.Core.Host;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>Host profiles for tests: a "Pilot-like" one (tool set name pilot, PILOT_* variables) checks that the profile really drives the names.</summary>
    internal static class TestProfiles
    {
        public static ChatProfile Pilotlike() => new ChatProfile
        {
            ProductId = "TestHost",
            AppName = "Pilot",
            ToolServerName = "pilot",
            SecretEnvironmentPrefixes = new[] { "PILOT_" },
        };
    }

    /// <summary>Two ends of a string channel inside the process: what A writes, B reads, and vice versa.</summary>
    internal sealed class DuplexPair : IDisposable
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private readonly IDisposable[] _owned;

        public TextReader ReaderA { get; }
        public TextWriter WriterA { get; }
        public TextReader ReaderB { get; }
        public TextWriter WriterB { get; }

        public DuplexPair()
        {
            var aToB = new AnonymousPipeServerStream(PipeDirection.Out);
            var aToBReader = new AnonymousPipeClientStream(PipeDirection.In, aToB.ClientSafePipeHandle);
            var bToA = new AnonymousPipeServerStream(PipeDirection.Out);
            var bToAReader = new AnonymousPipeClientStream(PipeDirection.In, bToA.ClientSafePipeHandle);

            WriterA = new StreamWriter(aToB, Utf8) { AutoFlush = true, NewLine = "\n" };
            ReaderB = new StreamReader(aToBReader, Utf8);
            WriterB = new StreamWriter(bToA, Utf8) { AutoFlush = true, NewLine = "\n" };
            ReaderA = new StreamReader(bToAReader, Utf8);
            _owned = new IDisposable[] { WriterA, ReaderB, WriterB, ReaderA, aToB, aToBReader, bToA, bToAReader };
        }

        public void Dispose()
        {
            foreach (var item in _owned)
            {
                try
                {
                    item.Dispose();
                }
                catch (Exception)
                {
                    // Already closed.
                }
            }
        }
    }

    internal static class Wait
    {
        public static bool Until(Func<bool> condition, int milliseconds = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);
            while (DateTime.UtcNow < deadline)
            {
                if (condition())
                    return true;
                System.Threading.Thread.Sleep(10);
            }
            return condition();
        }
    }

    internal sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pic-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, true);
            }
            catch (IOException)
            {
            }
        }
    }
}
