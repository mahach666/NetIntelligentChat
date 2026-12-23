using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Chat
{
    /// <summary>Limits of an external engine in words.</summary>
    internal static class EngineLimitTexts
    {
        /// <summary>The limit that ends first; null: there are none.</summary>
        public static EngineLimit Tightest(IReadOnlyList<EngineLimit> limits) => limits?.OrderByDescending(l => l.UsedPercent).FirstOrDefault();

        /// <summary>"5 hours: 32%". Rounded down: 100% is shown only when nothing is left.</summary>
        public static string Short(EngineLimit limit) => limit.Name + ": " + Percent(limit);

        public static string Percent(EngineLimit limit) => Math.Floor(limit.UsedPercent).ToString("0", CultureInfo.InvariantCulture) + "%";

        /// <summary>When the limit starts anew; empty when the engine does not say.</summary>
        public static string Reset(EngineLimit limit, DateTime now)
        {
            if (limit.ResetsAt == null)
                return "";
            var left = limit.ResetsAt.Value - now;
            if (left <= TimeSpan.Zero)
                return Loc.T("The limit has already been renewed.");
            var minutes = (int)Math.Ceiling(left.TotalMinutes);
            if (minutes < 60)
                return Loc.F("Renews in {0} min", minutes);
            if (minutes < 24 * 60)
                return Loc.F("Renews in {0} h {1} min", minutes / 60, minutes % 60);
            return Loc.F("Renews in {0} d {1} h", minutes / (24 * 60), minutes / 60 % 24);
        }
    }
}
