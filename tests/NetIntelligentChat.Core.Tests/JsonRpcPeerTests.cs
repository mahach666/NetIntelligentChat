using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Rpc;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    public class JsonRpcPeerTests
    {
        [Fact]
        public async Task Request_gets_result_from_other_side()
        {
            using (var pair = new DuplexPair())
            using (var a = new JsonRpcPeer(pair.ReaderA, pair.WriterA))
            using (var b = new JsonRpcPeer(pair.ReaderB, pair.WriterB))
            {
                b.OnRequest = (method, p) => Task.FromResult<JToken>(new JObject { ["echo"] = method + ":" + (string)p["x"] });
                a.Start();
                b.Start();

                var result = await a.SendRequestAsync("ping", new JObject { ["x"] = "1" });

                Assert.Equal("ping:1", (string)result["echo"]);
            }
        }

        [Fact]
        public async Task Error_response_becomes_JsonRpcException_with_code()
        {
            using (var pair = new DuplexPair())
            using (var a = new JsonRpcPeer(pair.ReaderA, pair.WriterA))
            using (var b = new JsonRpcPeer(pair.ReaderB, pair.WriterB))
            {
                b.OnRequest = (method, p) => throw new JsonRpcException(-32001, "closed");
                a.Start();
                b.Start();

                var ex = await Assert.ThrowsAsync<JsonRpcException>(() => a.SendRequestAsync("x"));

                Assert.Equal(-32001, ex.Code);
                Assert.Equal("closed", ex.Message);
            }
        }

        [Fact]
        public async Task Missing_handler_answers_method_not_found()
        {
            using (var pair = new DuplexPair())
            using (var a = new JsonRpcPeer(pair.ReaderA, pair.WriterA))
            using (var b = new JsonRpcPeer(pair.ReaderB, pair.WriterB))
            {
                a.Start();
                b.Start();

                var ex = await Assert.ThrowsAsync<JsonRpcException>(() => a.SendRequestAsync("unknown"));

                Assert.Equal(RpcCodes.MethodNotFound, ex.Code);
            }
        }

        [Fact]
        public void Notifications_arrive_in_order()
        {
            using (var pair = new DuplexPair())
            using (var a = new JsonRpcPeer(pair.ReaderA, pair.WriterA))
            using (var b = new JsonRpcPeer(pair.ReaderB, pair.WriterB))
            {
                var seen = new List<int>();
                b.OnNotification = (method, p) =>
                {
                    lock (seen)
                        seen.Add((int)p["n"]);
                };
                a.Start();
                b.Start();

                for (var i = 0; i < 50; i++)
                    a.SendNotification("tick", new JObject { ["n"] = i });

                Assert.True(Wait.Until(() => { lock (seen) return seen.Count == 50; }));
                lock (seen)
                    Assert.Equal(System.Linq.Enumerable.Range(0, 50), seen);
            }
        }

        [Fact]
        public async Task Pending_request_fails_when_other_side_closes()
        {
            using (var pair = new DuplexPair())
            using (var a = new JsonRpcPeer(pair.ReaderA, pair.WriterA))
            {
                a.Start();
                var pending = a.SendRequestAsync("never-answered");

                pair.WriterB.Dispose(); // B closes its output: A reads the end of the stream

                await Assert.ThrowsAsync<PeerClosedException>(() => pending);
                Assert.True(a.IsClosed);
                await Assert.ThrowsAsync<PeerClosedException>(() => a.SendRequestAsync("after-close"));
            }
        }

        [Fact]
        public void Non_json_lines_go_to_noise_handler_and_do_not_break_the_stream()
        {
            using (var pair = new DuplexPair())
            using (var b = new JsonRpcPeer(pair.ReaderB, pair.WriterB))
            {
                var noise = new List<string>();
                var notes = new List<string>();
                b.OnNoise = line => { lock (noise) noise.Add(line); };
                b.OnNotification = (m, p) => { lock (notes) notes.Add(m); };
                b.Start();

                pair.WriterA.WriteLine("Starting server on :8080");
                pair.WriterA.WriteLine("{\"jsonrpc\":\"2.0\",\"method\":\"hello\"}");

                Assert.True(Wait.Until(() => { lock (notes) return notes.Count == 1; }));
                lock (noise)
                    Assert.Equal(new[] { "Starting server on :8080" }, noise);
            }
        }
    }
}
