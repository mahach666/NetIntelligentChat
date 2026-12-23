using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Claude
{
    /// <summary>
    /// The limits of the account in the two forms the program gives them: the answer to <c>get_usage</c> (percent and ISO dates) and
    /// <c>rate_limit_event</c> in the middle of an answer (fractions and Unix seconds).
    /// </summary>
    internal static class ClaudeLimits
    {
        private const string Session = "five_hour";
        private const string Week = "seven_day";
        private const string ScopedPrefix = Week + "_";
        private static readonly string[] Windows = { Session, Week, ScopedPrefix + "opus", ScopedPrefix + "sonnet" };

        /// <summary>null: this account has no limits to show (an API key, a cloud provider).</summary>
        public static IReadOnlyList<EngineLimit> Read(JObject usage)
        {
            if (!ClaudeJson.Flag(usage?["rate_limits_available"]) || !(usage["rate_limits"] is JObject limits))
                return null;
            var found = new List<EngineLimit>();
            foreach (var window in Windows)
            {
                if (limits[window] is JObject values && Number(values["utilization"]) is double used)
                    found.Add(Create(window, used, Date(values["resets_at"])));
            }
            // The general list also has the weekly limits of single models, which have no field of their own.
            foreach (var item in (limits["limits"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var id = IdOf(item, out var model);
                if (id != null && found.All(l => l.Id != id) && Number(item["percent"]) is double used)
                    found.Add(Create(id, used, Date(item["resets_at"]), model));
            }
            return found;
        }

        /// <summary>The known limits with the news of a <c>rate_limit_event</c> laid over them; the same list when there is no news.</summary>
        public static IReadOnlyList<EngineLimit> Merge(IReadOnlyList<EngineLimit> known, JObject info)
        {
            var news = new List<EngineLimit>();
            if (info?["unifiedWindows"] is JObject windows)
            {
                foreach (var window in Windows)
                    AddFraction(news, window, windows[window] as JObject);
            }
            else if (Windows.Contains(ClaudeJson.Text(info?["rateLimitType"])))
            {
                AddFraction(news, ClaudeJson.Text(info["rateLimitType"]), info);
            }
            if (news.Count == 0)
                return known;
            var merged = (known ?? new EngineLimit[0]).Select(old => news.FirstOrDefault(l => l.Id == old.Id) ?? old).ToList();
            merged.AddRange(news.Where(l => merged.All(m => m.Id != l.Id)));
            return merged.OrderBy(Order).ToArray();
        }

        private static void AddFraction(List<EngineLimit> limits, string window, JObject values)
        {
            if (Number(values?["utilization"]) is double used)
                limits.Add(Create(window, used * 100, Number(values["resetsAt"]) is double seconds ? FromUnix(seconds) : null));
        }

        private static int Order(EngineLimit limit)
        {
            var index = Array.IndexOf(Windows, limit.Id);
            return index < 0 ? Windows.Length : index;
        }

        private static EngineLimit Create(string id, double used, DateTime? resets, string model = null)
        {
            var percent = Math.Max(0, Math.Min(100, used));
            return new EngineLimit { Id = id, Name = NameOf(id, model), UsedPercent = percent, ResetsAt = resets, Level = EngineLimit.LevelOf(percent) };
        }

        private static string NameOf(string id, string model)
        {
            if (id == Session)
                return Loc.T("5 hours");
            if (id == Week)
                return Loc.T("Week");
            model = model ?? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(id.Substring(ScopedPrefix.Length));
            return Loc.F("Week, {0}", model);
        }

        private static string IdOf(JObject item, out string model)
        {
            model = null;
            switch (ClaudeJson.Text(item["kind"]))
            {
                case "weekly_all":
                    return Week;
                case "weekly_scoped":
                    model = ClaudeJson.Text(((item["scope"] as JObject)?["model"] as JObject)?["display_name"]);
                    return string.IsNullOrWhiteSpace(model) ? null : ScopedPrefix + model.Trim().ToLowerInvariant();
                default:
                    return null;
            }
        }

        private static double? Number(JToken token) =>
            token != null && (token.Type == JTokenType.Integer || token.Type == JTokenType.Float) ? (double?)token : null;

        /// <summary>The JSON reader turns ISO dates into dates by itself, so both forms are possible.</summary>
        private static DateTime? Date(JToken token)
        {
            if (token?.Type == JTokenType.Date)
                return ((DateTimeOffset)token).UtcDateTime;
            return DateTimeOffset.TryParse(ClaudeJson.Text(token), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date.UtcDateTime : (DateTime?)null;
        }

        private static DateTime? FromUnix(double seconds) =>
            seconds > 0 && seconds < 253402300800d ? DateTimeOffset.FromUnixTimeSeconds((long)seconds).UtcDateTime : (DateTime?)null;
    }
}
