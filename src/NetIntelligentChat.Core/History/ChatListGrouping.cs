using System;
using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.History
{
    /// <summary>Группа чатов в списке слева: заголовок («Сегодня», «Вчера»…) и чаты от новых к старым.</summary>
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

    /// <summary>Разбивка списка чатов по давности и поиск по названию. Не зависит от окон, поэтому проверяется тестами.</summary>
    public static class ChatListGrouping
    {
        public static string Today => Loc.T("Сегодня");
        public static string Yesterday => Loc.T("Вчера");
        public static string ThisWeek => Loc.T("На этой неделе");
        public static string Earlier => Loc.T("Ранее");

        /// <summary>
        /// Раскладывает чаты по группам. Давность считается по местному календарному дню, а не по часам:
        /// чат, изменённый в 23:50, вечером ещё «сегодня», а в 00:10 уже «вчера». Пустые группы не возвращаются.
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

        /// <summary>Чаты, в названии или модели которых есть запрос (без учёта регистра). Пустой запрос возвращает всё.</summary>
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
