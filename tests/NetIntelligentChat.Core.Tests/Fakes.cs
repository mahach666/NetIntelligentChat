using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Host;

namespace NetIntelligentChat.Core.Tests
{
    internal sealed class RecordingSink : IChatSink
    {
        private readonly object _gate = new object();
        public List<string> Events { get; } = new List<string>();
        public StringBuilder Text { get; } = new StringBuilder();
        public StringBuilder Thoughts { get; } = new StringBuilder();
        public List<string> Errors { get; } = new List<string>();
        public List<string> Notices { get; } = new List<string>();
        public List<string> Finished { get; } = new List<string>();
        public List<ChatState> States { get; } = new List<ChatState>();
        public Func<AcpPermissionRequest, string> PermissionAnswer { get; set; } = r => null;
        public List<AcpPermissionRequest> PermissionRequests { get; } = new List<AcpPermissionRequest>();

        public string AllText
        {
            get
            {
                lock (_gate)
                    return Text.ToString();
            }
        }

        public void StateChanged(ChatState state, string detail)
        {
            lock (_gate)
                States.Add(state);
        }

        public void AssistantText(string chunk)
        {
            lock (_gate)
                Text.Append(chunk);
        }

        public void AssistantThought(string chunk)
        {
            lock (_gate)
                Thoughts.Append(chunk);
        }

        public void ToolActivity(string id, string title, string status)
        {
            lock (_gate)
                Events.Add("tool:" + id + ":" + title + ":" + status);
        }

        public void TurnFinished(string stopReason)
        {
            lock (_gate)
                Finished.Add(stopReason);
        }

        public void Error(string message)
        {
            lock (_gate)
                Errors.Add(message);
        }

        public void Notice(string message)
        {
            lock (_gate)
                Notices.Add(message);
        }

        public Task<string> AskPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation)
        {
            lock (_gate)
                PermissionRequests.Add(request);
            return Task.FromResult(PermissionAnswer(request));
        }
    }

    /// <summary>HTTP handler that answers according to a given script; remembers the request bodies.</summary>
    internal sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<int, HttpRequestMessage, string, HttpResponseMessage> _respond;
        public List<string> Bodies { get; } = new List<string>();
        public List<HttpRequestMessage> Requests { get; } = new List<HttpRequestMessage>();
        private int _count;

        public FakeHandler(Func<int, HttpRequestMessage, string, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync().ConfigureAwait(false);
            int index;
            lock (Bodies)
            {
                Bodies.Add(body);
                Requests.Add(request);
                index = _count++;
            }
            return _respond(index, request, body);
        }

        public static HttpResponseMessage Sse(params object[] chunks)
        {
            var sb = new StringBuilder();
            foreach (var chunk in chunks)
                sb.Append("data: ").Append(chunk is string s ? s : JObject.FromObject(chunk).ToString(Newtonsoft.Json.Formatting.None)).Append("\n\n");
            sb.Append("data: [DONE]\n\n");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sb.ToString(), new UTF8Encoding(false), "text/event-stream") };
        }

        public static object TextDelta(string text, string finish = null) =>
            new { choices = new[] { new { delta = new { content = text }, finish_reason = finish } } };

        public static object ToolDelta(int index, string id, string name, string arguments) =>
            new { choices = new[] { new { delta = new { tool_calls = new[] { new { index, id, function = new { name, arguments } } } }, finish_reason = (string)null } } };

        public static HttpResponseMessage Json(HttpStatusCode status, string json) =>
            new HttpResponseMessage(status) { Content = new StringContent(json, new UTF8Encoding(false), "application/json") };
    }

    internal sealed class FakeConfirmations : IConfirmationService
    {
        public ConfirmationDecision Decision { get; set; } = ConfirmationDecision.Approved;
        public List<ConfirmationRequest> Requests { get; } = new List<ConfirmationRequest>();
        public Action<ConfirmationRequest> OnRequest { get; set; }

        public Task<ConfirmationDecision> RequestAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation)
        {
            Requests.Add(request);
            OnRequest?.Invoke(request);
            return Task.FromResult(Decision);
        }
    }

}
