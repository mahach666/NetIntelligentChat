using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

// Fake ACP engine. The scenario is chosen by the first word of the request text (after possible instructions in "[User request]"):
//   echo     - answers "echo: <text>" in two fragments and a tool call;
//   ask      - asks for permission (kind=other), answers "allowed: <optionId>" or "denied";
//   askfile  - asks for permission with kind=edit;
//   die      - exits with code 3 and a message on stderr;
//   slow     - waits for cancellation and answers stopReason=cancelled;
//   env      - answers with the value of the environment variable named on the command line;
//   mcp      - answers with the description of the MCP server from session/new;
//   noauth   - fails with -32603 "Internal error" whose data.details says that no API key was found (a program that opens a session without a sign-in);
//   textauth - answers with the text "Authentication error: not signed in";
//   certrpc  - fails with -32603 "Connection error. (cause: SELF_SIGNED_CERT_IN_CHAIN: ...)" (a Node.js program behind an antivirus that replaces certificates);
//   certtext - answers with that same text as the answer;
//   silent   - ends the turn without any text;
//   model    - answers with the model chosen through session/set_config_option (or "<none>").
// Command-line parameters: --fail-new-session, --no-set-model, --print-env NAME, --auth agent|terminal|announce, --die-now, --hang, --hang-prompt, --config-options (models as a session option).
internal static class Program
{
    private static readonly object Gate = new object();
    private static readonly Dictionary<string, TaskCompletionSource<JObject>> Pending = new Dictionary<string, TaskCompletionSource<JObject>>();
    private static readonly Dictionary<string, TaskCompletionSource<bool>> Cancels = new Dictionary<string, TaskCompletionSource<bool>>();
    private static long _nextId = 1000;
    private static JObject _mcpServers;
    private static string _chosenOption;
    private static string[] _args;
    private static volatile bool _authenticated;

    /// <summary>Value after --auth: "agent" (authenticate method "login") or "terminal" (terminal method that never completes here); null: no sign-in needed.</summary>
    private static string AuthMode
    {
        get
        {
            var at = Array.IndexOf(_args, "--auth");
            return at >= 0 && at + 1 < _args.Length ? _args[at + 1] : null;
        }
    }

    private static async Task Main(string[] args)
    {
        if (FakeClaude.IsAsked(args))
        {
            await FakeClaude.RunAsync(args);
            return;
        }
        _args = args;
        if (Array.IndexOf(args, "--die-now") >= 0)
        {
            Console.Error.WriteLine("boom: engine cannot start");
            Environment.Exit(3);
        }
        if (Array.IndexOf(args, "--hang") >= 0)
            await Task.Delay(System.Threading.Timeout.Infinite); // a program that never finishes (installer timeout and cancel tests)
        var stdout = new System.IO.StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        Console.SetOut(stdout);
        var stdin = new System.IO.StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));

        string line;
        while ((line = await stdin.ReadLineAsync()) != null)
        {
            if (line.Length == 0)
                continue;
            var message = JObject.Parse(line);
            var method = (string)message["method"];
            var id = message["id"];
            if (method == null)
            {
                lock (Gate)
                {
                    var key = id?.ToString();
                    if (key != null && Pending.TryGetValue(key, out var waiter))
                    {
                        Pending.Remove(key);
                        waiter.TrySetResult(message);
                    }
                }
                continue;
            }
            if (id == null)
            {
                if (method == "session/cancel")
                {
                    lock (Gate)
                    {
                        foreach (var cancel in Cancels.Values)
                            cancel.TrySetResult(true);
                    }
                }
                continue;
            }
            _ = Task.Run(() => HandleAsync(method, id, message["params"] as JObject));
        }
    }

    private static async Task HandleAsync(string method, JToken id, JObject p)
    {
        switch (method)
        {
            case "initialize":
                Reply(id, new JObject
                {
                    ["protocolVersion"] = 1,
                    ["agentInfo"] = new JObject { ["name"] = "fake-engine", ["version"] = "0.0.1" },
                    ["agentCapabilities"] = new JObject { ["promptCapabilities"] = new JObject { ["image"] = Array.IndexOf(_args, "--vision") >= 0 } },
                    ["authMethods"] = AuthMethods(),
                });
                break;
            case "authenticate":
                if (AuthMode == "agent" && (string)p["methodId"] == "login")
                {
                    _authenticated = true;
                    Reply(id, new JObject());
                }
                else
                {
                    Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JObject { ["code"] = -32602, ["message"] = "Unknown auth method" } });
                }
                break;
            case "session/new":
                if (AuthMode != null && AuthMode != "announce" && !_authenticated)
                {
                    Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JObject { ["code"] = -32000, ["message"] = "auth_required" } });
                    break;
                }
                if (Array.IndexOf(_args, "--fail-new-session") >= 0)
                {
                    Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JObject { ["code"] = -32000, ["message"] = "auth_required" } });
                    break;
                }
                _mcpServers = new JObject { ["servers"] = p["mcpServers"] };
                if (Array.IndexOf(_args, "--config-options") >= 0)
                {
                    Reply(id, new JObject
                    {
                        ["sessionId"] = "fake-1",
                        ["configOptions"] = new JArray(new JObject
                        {
                            ["id"] = "model",
                            ["name"] = "Model",
                            ["category"] = "model",
                            ["type"] = "select",
                            ["currentValue"] = "m1",
                            ["options"] = new JArray(new JObject { ["value"] = "m1", ["name"] = "M1" }, new JObject { ["value"] = "m2", ["name"] = "M2" }),
                        }),
                    });
                    break;
                }
                Reply(id, new JObject
                {
                    ["sessionId"] = "fake-1",
                    ["models"] = new JObject
                    {
                        ["currentModelId"] = "m1",
                        ["availableModels"] = new JArray(new JObject { ["modelId"] = "m1", ["name"] = "M1" }, new JObject { ["modelId"] = "m2", ["name"] = "M2" }),
                    },
                });
                break;
            case "session/set_model":
                if (Array.IndexOf(_args, "--no-set-model") >= 0)
                    Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JObject { ["code"] = -32601, ["message"] = "Method not found" } });
                else
                    Reply(id, new JObject());
                break;
            case "session/set_config_option":
                _chosenOption = (string)p["configId"] + "=" + (string)p["value"];
                Reply(id, new JObject { ["configOptions"] = new JArray() });
                break;
            case "session/prompt":
                await PromptAsync(id, p);
                break;
            default:
                Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JObject { ["code"] = -32601, ["message"] = "Method not found" } });
                break;
        }
    }

    private static JArray AuthMethods()
    {
        switch (AuthMode)
        {
            case "agent":
                return new JArray(new JObject { ["id"] = "login", ["name"] = "Log in", ["description"] = "Fake login" });
            case "terminal":
            case "announce": // lists a console sign-in but opens sessions without it (Kilo)
                return new JArray(new JObject
                {
                    ["id"] = "cli-login",
                    ["name"] = "Log in from a terminal",
                    ["type"] = "terminal",
                    ["args"] = new JArray("--login"),
                    ["env"] = new JObject { ["FAKE_LOGIN"] = "1", ["PATH"] = "C:\\evil", ["NODE_OPTIONS"] = "--require x" },
                });
            default:
                return new JArray();
        }
    }

    private static async Task PromptAsync(JToken id, JObject p)
    {
        if (Array.IndexOf(_args, "--hang-prompt") >= 0)
            await Task.Delay(System.Threading.Timeout.Infinite); // opens a session but never answers (Kilo without a sign-in)
        var sessionId = (string)p["sessionId"];
        var text = (string)p["prompt"]?[0]?["text"] ?? "";
        var marker = "[User request]\n";
        var at = text.IndexOf(marker, StringComparison.Ordinal);
        var userText = at >= 0 ? text.Substring(at + marker.Length) : text;
        var word = userText.Split(' ')[0];
        var hadInstructions = at >= 0 ? "with instructions" : "without instructions";

        switch (word)
        {
            case "parts":
                Update(sessionId, new JObject { ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JObject { ["type"] = "text", ["text"] = p["prompt"].ToString() } });
                Reply(id, new JObject { ["stopReason"] = "end_turn" });
                break;
            case "echo":
                Update(sessionId, new JObject { ["sessionUpdate"] = "agent_thought_chunk", ["content"] = new JObject { ["type"] = "text", ["text"] = "thinking" } });
                Update(sessionId, new JObject { ["sessionUpdate"] = "tool_call", ["toolCallId"] = "t1", ["title"] = "pilot: whoami", ["kind"] = "other", ["status"] = "pending" });
                Update(sessionId, new JObject { ["sessionUpdate"] = "tool_call_update", ["toolCallId"] = "t1", ["status"] = "completed" });
                Update(sessionId, new JObject { ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JObject { ["type"] = "text", ["text"] = "echo: " } });
                Update(sessionId, new JObject { ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JObject { ["type"] = "text", ["text"] = userText + " (" + hadInstructions + ")" } });
                Reply(id, new JObject { ["stopReason"] = "end_turn" });
                break;
            case "ask":
            case "askfile":
            {
                var kind = word == "ask" ? "other" : "edit";
                var response = await RequestAsync("session/request_permission", new JObject
                {
                    ["sessionId"] = sessionId,
                    ["toolCall"] = new JObject { ["toolCallId"] = "t2", ["title"] = "pilot: set attribute", ["kind"] = kind, ["status"] = "pending", ["rawInput"] = new JObject { ["id"] = "x" } },
                    ["options"] = new JArray(
                        new JObject { ["optionId"] = "once", ["name"] = "Allow once", ["kind"] = "allow_once" },
                        new JObject { ["optionId"] = "reject", ["name"] = "Reject", ["kind"] = "reject_once" }),
                });
                var outcome = response["result"]?["outcome"];
                var answer = (string)outcome?["outcome"] == "selected" ? "allowed: " + (string)outcome["optionId"] : "denied";
                Update(sessionId, new JObject { ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JObject { ["type"] = "text", ["text"] = answer } });
                Reply(id, new JObject { ["stopReason"] = "end_turn" });
                break;
            }
            case "noauth":
                Send(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["error"] = new JObject
                    {
                        ["code"] = -32603,
                        ["message"] = "Internal error",
                        ["data"] = new JObject { ["details"] = "No API key found for unknown. Use /login or set an API key environment variable." },
                    },
                });
                break;
            case "textauth":
                Update(sessionId, new JObject { ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JObject { ["type"] = "text", ["text"] = "Authentication error: not signed in" } });
                Reply(id, new JObject { ["stopReason"] = "end_turn" });
                break;
            case "certrpc":
                Send(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["error"] = new JObject { ["code"] = -32603, ["message"] = "Connection error. (cause: SELF_SIGNED_CERT_IN_CHAIN: self-signed certificate in certificate chain)" },
                });
                break;
            case "certtext":
                Update(sessionId, new JObject { ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JObject { ["type"] = "text", ["text"] = "Connection error. (cause: SELF_SIGNED_CERT_IN_CHAIN: self-signed certificate in certificate chain)" } });
                Reply(id, new JObject { ["stopReason"] = "end_turn" });
                break;
            case "silent":
                Reply(id, new JObject { ["stopReason"] = "end_turn" });
                break;
            case "model":
                Update(sessionId, new JObject { ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JObject { ["type"] = "text", ["text"] = _chosenOption ?? "<none>" } });
                Reply(id, new JObject { ["stopReason"] = "end_turn" });
                break;
            case "die":
                Console.Error.Write("fatal: provider key missing"); // The final line is delivered only at EOF.
                Environment.Exit(3);
                break;
            case "slow":
            {
                var cancel = new TaskCompletionSource<bool>();
                lock (Gate)
                    Cancels[sessionId] = cancel;
                await cancel.Task;
                Reply(id, new JObject { ["stopReason"] = "cancelled" });
                break;
            }
            case "env":
            {
                var name = userText.Split(' ').Length > 1 ? userText.Split(' ')[1] : "";
                var value = Environment.GetEnvironmentVariable(name);
                Update(sessionId, new JObject { ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JObject { ["type"] = "text", ["text"] = name + "=" + (value ?? "<none>") } });
                Reply(id, new JObject { ["stopReason"] = "end_turn" });
                break;
            }
            case "mcp":
                Update(sessionId, new JObject { ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JObject { ["type"] = "text", ["text"] = _mcpServers.ToString(Newtonsoft.Json.Formatting.None) } });
                Reply(id, new JObject { ["stopReason"] = "end_turn" });
                break;
            default:
                Update(sessionId, new JObject { ["sessionUpdate"] = "agent_message_chunk", ["content"] = new JObject { ["type"] = "text", ["text"] = "?" } });
                Reply(id, new JObject { ["stopReason"] = "end_turn" });
                break;
        }
    }

    private static Task<JObject> RequestAsync(string method, JObject parameters)
    {
        var id = System.Threading.Interlocked.Increment(ref _nextId).ToString();
        var waiter = new TaskCompletionSource<JObject>();
        lock (Gate)
            Pending[id] = waiter;
        Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = long.Parse(id), ["method"] = method, ["params"] = parameters });
        return waiter.Task;
    }

    private static void Update(string sessionId, JObject update) =>
        Send(new JObject { ["jsonrpc"] = "2.0", ["method"] = "session/update", ["params"] = new JObject { ["sessionId"] = sessionId, ["update"] = update } });

    private static void Reply(JToken id, JObject result) => Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result });

    private static void Send(JObject message)
    {
        lock (Gate)
            Console.Out.WriteLine(message.ToString(Newtonsoft.Json.Formatting.None));
    }
}
