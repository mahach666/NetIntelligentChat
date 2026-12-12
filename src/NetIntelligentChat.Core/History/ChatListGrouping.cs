using System;
using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.History
{
    /// <summary>A group of chats in the list on the left: a header ("Today", "Yesterday"…) and the chats from newest to oldest.</summary>
    public sealed class ChatGroup
    {
        public ChatGroup(string title, IReadOnlyList<ChatSummary> chats)
        {
            Title = title;
            Chats = chats;
        }

        public string Title { get; }
        public IReadOnlyList<ChatSummary> Chats { get; }
    }

    /// <summary>Splitting the chat list by age and searching by title. Independent of windows, so it is covered by tests.</summary>
    public static class ChatListGrouping
    {
        public static string Today => Loc.T("Today");
        public static string Yesterday => Loc.T("Yesterday");
        public static string ThisWeek => Loc.T("This week");
        public static string Earlier => Loc.T("Earlier");

        /// <summary>
        /// Lays the chats out in groups. Age is counted by the local calendar day, not by hours:
        /// a chat changed at 23:50 is still "today" in the evening and already "yesterday" at 00:10. Empty groups are not returned.
        /// </summary>
        public static IReadOnlyList<ChatGroup> Group(IEnumerable<ChatSummary> chats, DateTime nowLocal)
        {
            var today = nowLocal.Date;
            var buckets = new[] { new List<ChatSummary>(), new List<ChatSummary>(), new List<ChatSummary>(), new List<ChatSummary>() };
            foreach (var chat in (chats ?? Enumerable.Empty<ChatSummary>()).OrderByDescending(c => c.UpdatedUtc))
            {
                var days = (today - chat.UpdatedUtc.ToLocalTime().Date).Days;
                var index = days <= 0 ? 0 : days == 1 ? 1 : days < 7 ? 2 : 3;
                buckets[index].Add(chat);
            }

            var titles = new[] { Today, Yesterday, ThisWeek, Earlier };
            var result = new List<ChatGroup>();
            for (var i = 0; i < buckets.Length; i++)
            {
                if (buckets[i].Count > 0)
                    result.Add(new ChatGroup(titles[i], buckets[i]));
            }
            return result;
        }

        /// <summary>Chats whose title or model contains the query (case-insensitive). An empty query returns everything.</summary>
        public static IReadOnlyList<ChatSummary> Filter(IEnumerable<ChatSummary> chats, string query)
        {
            var all = (chats ?? Enumerable.Empty<ChatSummary>()).ToList();
            var text = (query ?? "").Trim();
            if (text.Length == 0)
                return all;
            return all.Where(c => Contains(c.Title, text) || Contains(c.Model, text)).ToList();
        }

        private static bool Contains(string source, string text) =>
            !string.IsNullOrEmpty(source) && source.IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0;
    }
}
