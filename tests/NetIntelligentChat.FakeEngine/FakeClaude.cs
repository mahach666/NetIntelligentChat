using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

// Fake "claude" program: the message stream of "claude -p --input-format stream-json --output-format stream-json" as version 2.1.334 was seen to write it.
// Runs instead of the ACP engine when "stream-json" is among the arguments. The scenario is the first word of the message:
//   echo     - a thought, a call of the tool whoami, the answer in two pieces, then the complete messages that repeat the pieces;
//   ask      - asks for permission to call delete_walls of the application and reports the decision;
//   read     - the same for whoami, a tool that only reads;
//   foreign  - the same for a tool of its own (Bash);
//   parts    - answers with the content of the message as JSON;
//   args     - answers with the command line; env NAME - with a variable;
//   whole    - an answer without pieces (what the program writes itself);
//   slow     - works until it is interrupted; stubborn - does not stop even then;
//   noauth   - the sign-in was not accepted; overload - the service failed;
//   garbage  - lines the client does not know, then the answer; die - exits with code 3;
//   choice   - answers with the model and the effort in use; limits - news about the 5 hour limit in the middle of the answer.
// Command-line parameters: --signed-out, --api-key, --no-tools (the bridge did not start), --too-old (does not know an option), --tool-server NAME,
//   --no-controls (does not know the requests for model, effort and limits), --die-on-choice (exits when the model is chosen), --refuse-effort.
internal static class FakeClaude
{
    private static readonly object Gate = new object();
    private static readonly Dictionary<string, TaskCompletionSource<JObject>> Asked = new Dictionary<string, TaskCompletionSource<JObject>>();
    private static readonly TaskCompletionSource<bool> Interrupted = new TaskCompletionSource<bool>();
    private static string[] _args;
    private static int _next;
    private static string _model;
    private static string _effort;
    private static int _usageAsked;

    private static bool Has(string flag) => Array.IndexOf(_args, flag) >= 0;

    public static bool IsAsked(string[] args) => Array.IndexOf(args, "stream-json") >= 0;

    public static async Task RunAsync(string[] args)
    {
        _args = args;
        _model = ValueOf("--model") ?? "default";
        _effort = ValueOf("--effort");
        if (Has("--too-old"))
        {
            Console.Error.WriteLine("error: unknown option '--restricted'");
            Environment.Exit(1);
        }
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" });
        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        string line;
        while ((line = await stdin.ReadLineAsync()) != null)
        {
            var message = JObject.Parse(line);
            switch ((string)message["type"])
            {
                case "control_request":
                    Control(message);
                    break;
                case "control_response":
                    lock (Gate)
                    {
                        if (Asked.TryGetValue((string)message["response"]["request_id"], out var waiting))
                            waiting.TrySetResult((JObject)message["response"]["response"]);
                    }
                    break;
                case "user":
                    _ = Task.Run(() => AnswerAsync((JArray)message["message"]["content"]));
                    break;
            }
        }
    }

    private static string ValueOf(string option)
    {
        var index = Array.IndexOf(_args, option);
        return index < 0 ? null : _args[index + 1];
    }

    private static void Control(JObject message)
    {
        var id = message["request_id"];
        var subtype = (string)message["request"]["subtype"];
        if (Has("--no-controls") && subtype != "initialize" && subtype != "interrupt")
            subtype = "";
        switch (subtype)
        {
            case "set_model":
                if (Has("--die-on-choice"))
                    System.Environment.Exit(3);
                var model = (string)message["request"]["model"];
                if (model != "default" && model != "opus" && model != "haiku")
                {
                    Refuse(id, "Unknown model: " + model);
                    break;
                }
                _model = model;
                // The program repeats the command as a message of the user.
                Send(new JObject { ["type"] = "user", ["message"] = new JObject { ["role"] = "user", ["content"] = "<local-command-stdout>Set model</local-command-stdout>" }, ["isReplay"] = true });
                Control(id, new JObject { ["model"] = "full-name-of-" + model });
                break;
            case "apply_flag_settings" when Has("--refuse-effort"):
                Refuse(id, "No effort today");
                break;
            case "apply_flag_settings":
                var effort = (string)message["request"]["settings"]["effortLevel"];
                _effort = Array.IndexOf(new[] { "low", "medium", "high", "xhigh", "max" }, effort) < 0 ? null : effort; // an unknown level is not an error for it
                Control(id, new JObject());
                break;
            case "get_usage":
                _usageAsked++;
                Control(id, Has("--api-key") ? new JObject { ["rate_limits_available"] = false, ["rate_limits"] = null } : Usage((bool?)message["request"]["skip_behaviors"] == true));
                break;
            case "initialize":
                var account = Has("--signed-out") ? new JObject { ["tokenSource"] = "none", ["apiProvider"] = "firstParty" }
                    : Has("--api-key") ? new JObject { ["tokenSource"] = "none", ["apiKeySource"] = "ANTHROPIC_API_KEY", ["apiProvider"] = "firstParty" }
                    : new JObject { ["tokenSource"] = "claude.ai", ["email"] = "user@example.com", ["subscriptionType"] = "Claude Max", ["apiProvider"] = "firstParty" };
                Control(id, new JObject
                {
                    ["models"] = new JArray(
                        new JObject { ["value"] = "default", ["displayName"] = "Default (recommended)" },
                        new JObject
                        {
                            ["value"] = "opus", ["displayName"] = "Opus", ["description"] = "For complex work",
                            ["supportsEffort"] = true, ["supportedEffortLevels"] = new JArray("low", "medium", "high", "max", "turbo"),
                        }),
                    ["account"] = account,
                    ["claude_code_version"] = "9.9.9",
                });
                break;
            case "interrupt":
                Control(id, new JObject());
                Interrupted.TrySetResult(true);
                break;
            default:
                Refuse(id, "Unsupported control request subtype: " + (string)message["request"]["subtype"]);
                break;
        }
    }

    private static void Refuse(JToken id, string error) =>
        Send(new JObject { ["type"] = "control_response", ["response"] = new JObject { ["subtype"] = "error", ["request_id"] = id, ["error"] = error } });

    private static JObject Usage(bool withoutBehaviors) => new JObject
    {
        ["subscription_type"] = "max",
        ["rate_limits_available"] = withoutBehaviors,
        ["rate_limits"] = new JObject
        {
            ["five_hour"] = new JObject { ["utilization"] = 10 + _usageAsked, ["resets_at"] = "2030-01-01T05:00:00+00:00" },
            ["seven_day"] = new JObject { ["utilization"] = 93.5, ["resets_at"] = "2030-01-05T00:00:00+00:00" },
            ["seven_day_opus"] = null,
            ["limits"] = new JArray(
                new JObject { ["kind"] = "weekly_all", ["percent"] = 94, ["resets_at"] = "2030-01-05T00:00:00+00:00", ["scope"] = null },
                new JObject
                {
                    ["kind"] = "weekly_scoped", ["percent"] = 80, ["resets_at"] = "2030-01-05T00:00:00+00:00",
                    ["scope"] = new JObject { ["model"] = new JObject { ["id"] = null, ["display_name"] = "Fable" } },
                },
                new JObject { ["kind"] = "something_new", ["percent"] = 50 }),
        },
    };

    private static void Control(JToken id, JObject answer) =>
        Send(new JObject { ["type"] = "control_response", ["response"] = new JObject { ["subtype"] = "success", ["request_id"] = id, ["response"] = answer } });

    private static async Task AnswerAsync(JArray content)
    {
        var server = Has("--tool-server") ? _args[Array.IndexOf(_args, "--tool-server") + 1] : "pilot";
        Send(new JObject
        {
            ["type"] = "system",
            ["subtype"] = "init",
            ["tools"] = new JArray(),
            ["mcp_servers"] = new JArray(new JObject { ["name"] = server, ["status"] = Has("--no-tools") ? "failed" : "connected" }),
        });
        var text = (string)content[0]["text"] ?? "";
        var words = text.Trim().Split(' ');
        switch (words[0])
        {
            case "echo":
                Event(new JObject { ["type"] = "message_start", ["message"] = new JObject { ["id"] = "m1" } });
                Delta("thinking_delta", "thinking", "thinking");
                Event(new JObject { ["type"] = "content_block_start", ["index"] = 1, ["content_block"] = Tool("t1", "mcp__" + server + "__whoami") });
                Assistant("m1", new JObject { ["type"] = "thinking", ["thinking"] = "thinking" });
                Assistant("m1", Tool("t1", "mcp__" + server + "__whoami"));
                ToolResult("t1", false);
                Event(new JObject { ["type"] = "message_start", ["message"] = new JObject { ["id"] = "m2" } });
                Delta("text_delta", "text", "echo: ");
                Delta("text_delta", "text", text);
                Assistant("m2", Text("echo: " + text));
                Finish();
                break;
            case "ask":
                await AskAsync("mcp__" + server + "__delete_walls");
                break;
            case "read":
                await AskAsync("mcp__" + server + "__whoami");
                break;
            case "foreign":
                await AskAsync("Bash");
                break;
            case "parts":
                Say(content.ToString(Newtonsoft.Json.Formatting.None));
                Finish();
                break;
            case "args":
                Say(string.Join("|", _args));
                Finish();
                break;
            case "env":
                Say(words[1] + "=" + (Environment.GetEnvironmentVariable(words[1]) ?? "<none>"));
                Finish();
                break;
            case "choice":
                Say(_model + "/" + (_effort ?? "auto"));
                Finish();
                break;
            case "limits":
                Send(new JObject
                {
                    ["type"] = "rate_limit_event",
                    ["rate_limit_info"] = new JObject
                    {
                        ["status"] = "allowed_warning", ["rateLimitType"] = "five_hour", ["utilization"] = 0.85, ["resetsAt"] = 1893474000,
                        ["unifiedWindows"] = new JObject { ["five_hour"] = new JObject { ["utilization"] = 0.85, ["resetsAt"] = 1893474000 } },
                    },
                });
                Say("OK");
                Finish();
                break;
            case "whole":
                Assistant("m9", Text("said at once"));
                Finish();
                break;
            case "slow":
                Say("working");
                await Interrupted.Task;
                Send(new JObject { ["type"] = "result", ["subtype"] = "error_during_execution", ["is_error"] = true, ["terminal_reason"] = "aborted_streaming", ["stop_reason"] = null });
                break;
            case "stubborn":
                break;
            case "noauth":
                Fail("authentication_failed", "Not logged in · Please run /login");
                break;
            case "overload":
                Fail("server_error", "API Error: 529 Overloaded");
                break;
            case "garbage":
                Console.Out.WriteLine("this is not JSON");
                Send(new JObject { ["type"] = "something_new" });
                Send(new JObject { ["type"] = "stream_event", ["event"] = "text" });
                Send(new JObject { ["type"] = "assistant", ["message"] = new JObject { ["content"] = 5 } });
                Say("still here");
                Finish();
                break;
            case "die":
                Console.Error.Write("fatal: out of memory");
                Environment.Exit(3);
                break;
            default:
                Say("OK");
                Finish();
                break;
        }
    }

    /// <summary>One permission question; the decision becomes the answer.</summary>
    private static async Task AskAsync(string tool)
    {
        var id = "q" + System.Threading.Interlocked.Increment(ref _next);
        var waiting = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (Gate)
            Asked[id] = waiting;
        Assistant("m3", Tool("t2", tool));
        Send(new JObject
        {
            ["type"] = "control_request",
            ["request_id"] = id,
            ["request"] = new JObject { ["subtype"] = "can_use_tool", ["tool_name"] = tool, ["input"] = new JObject { ["id"] = "x" }, ["tool_use_id"] = "t2" },
        });
        var decision = await waiting.Task;
        ToolResult("t2", (string)decision["behavior"] != "allow");
        Say(decision.ToString(Newtonsoft.Json.Formatting.None));
        Finish();
    }

    private static JObject Text(string text) => new JObject { ["type"] = "text", ["text"] = text };

    private static JObject Tool(string id, string name) => new JObject { ["type"] = "tool_use", ["id"] = id, ["name"] = name, ["input"] = new JObject() };

    private static void Say(string text)
    {
        var id = "say" + System.Threading.Interlocked.Increment(ref _next);
        Event(new JObject { ["type"] = "message_start", ["message"] = new JObject { ["id"] = id } });
        Delta("text_delta", "text", text);
        Assistant(id, Text(text));
    }

    private static void Event(JObject streamed) => Send(new JObject { ["type"] = "stream_event", ["event"] = streamed, ["parent_tool_use_id"] = null });

    private static void Delta(string type, string field, string text) =>
        Event(new JObject { ["type"] = "content_block_delta", ["index"] = 0, ["delta"] = new JObject { ["type"] = type, [field] = text } });

    private static void Assistant(string id, JObject block) =>
        Send(new JObject { ["type"] = "assistant", ["parent_tool_use_id"] = null, ["message"] = new JObject { ["id"] = id, ["role"] = "assistant", ["content"] = new JArray(block) } });

    private static void ToolResult(string id, bool error) => Send(new JObject
    {
        ["type"] = "user",
        ["parent_tool_use_id"] = null,
        ["message"] = new JObject
        {
            ["role"] = "user",
            ["content"] = new JArray(new JObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["is_error"] = error, ["content"] = "done" }),
        },
    });

    private static void Fail(string kind, string text)
    {
        Send(new JObject
        {
            ["type"] = "assistant",
            ["error"] = kind,
            ["message"] = new JObject { ["id"] = "s1", ["model"] = "<synthetic>", ["content"] = new JArray(Text(text)) },
        });
        Send(new JObject { ["type"] = "result", ["subtype"] = "success", ["is_error"] = true, ["stop_reason"] = "stop_sequence", ["terminal_reason"] = "api_error", ["result"] = text });
    }

    private static void Finish() =>
        Send(new JObject { ["type"] = "result", ["subtype"] = "success", ["is_error"] = false, ["stop_reason"] = "end_turn", ["terminal_reason"] = "completed", ["result"] = "" });

    private static void Send(JObject message)
    {
        lock (Gate)
            Console.Out.WriteLine(message.ToString(Newtonsoft.Json.Formatting.None));
    }
}
