using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace NetIntelligentChat.Core.Chat
{
    // A saved goal is always inert until explicitly resumed by the user.
    public sealed class ChatGoal
    {
        public const int Limit = 5;
        public string Objective { get; set; }
        public int Turns { get; set; }
        public bool Done { get; set; }
        [JsonIgnore] public bool Running { get; private set; }
        private int _remaining;

        public void Resume()
        {
            if (Done || string.IsNullOrWhiteSpace(Objective))
                return;
            Running = true;
            _remaining = Limit;
        }

        public void Pause() => Running = false;

        public string NextPrompt() => NextTurn(null).Text;

        internal ChatPrompt NextTurn(IReadOnlyList<ChatAttachment> files)
        {
            if (!Running || _remaining == 0)
                throw new InvalidOperationException();
            _remaining--;
            Turns++;
            return new ChatPrompt("User goal: " + Objective, files, isGoal: true);
        }

        internal const string Instructions =
                "Work toward this goal within the existing permissions. " +
                "Verify results and report progress in the user's language. End with a standalone line [GOAL_DONE] only when verified. " +
                "Use [GOAL_CONTINUE] only when another turn can make concrete progress without further input. " +
                "Otherwise ask the user and stop. Never retry a denied action.";

        private const string DoneSignal = "[GOAL_DONE]";
        private const string ContinueSignal = "[GOAL_CONTINUE]";

        private static string Signal(string answer, out int start)
        {
            var text = (answer ?? "").TrimEnd();
            start = text.LastIndexOf('\n') + 1;
            var last = text.Substring(start).Trim();
            return last == DoneSignal || last == ContinueSignal ? last : null;
        }

        /// <summary>Only the final standalone protocol line is private to a goal turn.</summary>
        public static string VisibleAnswer(string answer) =>
            Signal(answer, out var start) == null ? answer : answer.Substring(0, start).TrimEnd();

        public bool Finish(string reason, string answer)
        {
            if (!Running)
                return false;
            var last = Signal(answer, out _);
            Done = reason == "end_turn" && last == DoneSignal;
            Running = reason == "end_turn" && last == ContinueSignal && _remaining > 0;
            return Running;
        }
    }
}
