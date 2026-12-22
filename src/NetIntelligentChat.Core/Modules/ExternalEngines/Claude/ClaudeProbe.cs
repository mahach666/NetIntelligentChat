using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Rpc;

namespace NetIntelligentChat.Core.Claude
{
    /// <summary>The "Check the program" button for the <c>claude</c> program: starts it, reads its models and account, optionally asks for a one-word answer. Never signs in.</summary>
    internal static class ClaudeProbe
    {
        public static async Task<EngineProbeResult> RunAsync(EngineLaunch launch, TimeSpan timeout, CancellationToken cancellation, string testMessage)
        {
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                limit.CancelAfter(timeout);
                EngineProcess engine = null;
                ClaudeStream stream = null;
                try
                {
                    var answer = new StringBuilder();
                    string failure = null;
                    var finished = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
                    engine = EngineProcess.Start(launch);
                    stream = new ClaudeStream(engine.Output, engine.Input)
                    {
                        OnMessage = message =>
                        {
                            var type = ClaudeJson.Text(message["type"]);
                            if (type == "assistant")
                            {
                                failure = ClaudeJson.Text(message["error"]) ?? failure;
                                foreach (var block in ClaudeJson.Blocks((message["message"] as JObject)?["content"]).OfType<JObject>().Where(b => ClaudeJson.Text(b["type"]) == "text"))
                                    answer.Append(ClaudeJson.Text(block["text"]));
                            }
                            else if (type == "result")
                            {
                                finished.TrySetResult(message);
                            }
                        },
                    };
                    stream.Start();

                    var info = ClaudeInfo.Parse(await stream.InitializeAsync(limit.Token).ConfigureAwait(false));
                    var result = new EngineProbeResult
                    {
                        Status = info.SignedIn ? EngineProbeStatus.Ready : EngineProbeStatus.SignInRequired,
                        AgentName = launch.DisplayName,
                        AgentVersion = info.Version,
                        Models = info.Models,
                        Message = info.SignedIn ? Describe(launch, info) : Loc.F("{0} started but needs you to sign in. Press Sign in.", launch.DisplayName),
                    };
                    if (!info.SignedIn || string.IsNullOrEmpty(testMessage))
                        return result;

                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    stream.SendUser(ClaudeTexts.Content(testMessage, null));
                    using (limit.Token.Register(() => finished.TrySetCanceled()))
                    {
                        await Task.WhenAny(finished.Task, stream.Completion).ConfigureAwait(false);
                        if (!finished.Task.IsCompleted)
                            throw new PeerClosedException("The connection was closed by the other side");
                        var end = ClaudeTurnResult.Parse(await finished.Task.ConfigureAwait(false), false);
                        if (end.Error != null)
                        {
                            var signIn = failure == ClaudeTexts.AuthenticationFailed;
                            result.Status = signIn ? EngineProbeStatus.SignInRequired : EngineProbeStatus.Failed;
                            result.Message = signIn
                                ? Loc.F("{0} started but is not signed in: {1}", launch.DisplayName, end.Error)
                                : EngineHints.Add(Loc.F("{0} started but could not answer the test message: {1}", launch.DisplayName, end.Error), end.Error);
                        }
                        else if (answer.ToString().Trim().Length == 0)
                        {
                            result.Status = EngineProbeStatus.Failed;
                            result.Message = Loc.F("{0} started but sent no answer to the test message (it stopped with “{1}”).", launch.DisplayName, end.StopReason);
                        }
                        else
                        {
                            result.Message += " " + Loc.F("It answered the test message in {0} s.", Math.Max(1, (int)Math.Round(watch.Elapsed.TotalSeconds)));
                        }
                    }
                    return result;
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    return Failed(engine?.RecentStderr(), Loc.F("{0} did not answer in {1} seconds.", launch.DisplayName, (int)timeout.TotalSeconds));
                }
                catch (Exception ex) when (ex is IOException || ex is System.ComponentModel.Win32Exception)
                {
                    var stderr = engine == null ? "" : await engine.FinalStderrAsync().ConfigureAwait(false);
                    return Failed(stderr, Loc.F("Could not start {0}: {1}", launch.DisplayName, ex.Message));
                }
                finally
                {
                    stream?.Dispose();
                    engine?.Dispose();
                }
            }
        }

        private static string Describe(EngineLaunch launch, ClaudeInfo info) => string.Join(" ", new[]
        {
            Loc.T("Works."),
            (launch.DisplayName + " " + info.Version).Trim() + ".",
            info.DescribeAccount(),
            Loc.F("Models offered: {0}.", info.Models.Length),
        }.Where(part => part.Length > 0));

        private static EngineProbeResult Failed(string stderr, string message)
        {
            var lines = (stderr ?? "").Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
            var tail = string.Join("\n", lines.Skip(Math.Max(0, lines.Length - 6)));
            return new EngineProbeResult
            {
                Status = EngineProbeStatus.Failed,
                Message = EngineHints.Add(message + (tail.Length == 0 ? "" : "\n" + tail), stderr),
                Diagnostics = tail,
            };
        }
    }
}
