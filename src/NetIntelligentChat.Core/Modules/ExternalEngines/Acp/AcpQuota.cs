using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Chat;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>Reads a value of an engine's message without throwing: a field of an unexpected type counts as absent.</summary>
    internal static class AcpJson
    {
        public static string Text(JToken token) => token != null && token.Type == JTokenType.String ? (string)token : null;

        public static double? Number(JToken token) =>
            token != null && (token.Type == JTokenType.Integer || token.Type == JTokenType.Float) ? (double?)token : null;

        /// <summary>The JSON reader turns ISO dates into dates by itself, so both forms are possible.</summary>
        public static DateTime? Date(JToken token)
        {
            if (token?.Type == JTokenType.Date)
                return ((DateTimeOffset)token).UtcDateTime;
            return DateTimeOffset.TryParse(Text(token), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date.UtcDateTime : (DateTime?)null;
        }
    }

    /// <summary>The unstable ACP quota: the answer to <c>quota/status</c> and the notification <c>quota/status_update</c> have the same snapshot of pools with meters.</summary>
    internal static class AcpQuota
    {
        /// <summary>The meters that tell how much is used, as limits. Null: this is not a snapshot; an empty list: the engine has no data.</summary>
        public static IReadOnlyList<EngineLimit> Read(JToken snapshot)
        {
            if (!((snapshot as JObject)?["pools"] is JArray pools))
                return null;

            var found = new List<KeyValuePair<JObject, JObject>>();
            foreach (var pool in pools.OfType<JObject>())
            {
                foreach (var meter in (pool["meters"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    if (UsedPercent(meter) != null)
                        found.Add(new KeyValuePair<JObject, JObject>(pool, meter));
                }
            }

            var shown = found.Select(f => f.Key).Distinct().Count();
            var limits = new List<EngineLimit>();
            foreach (var pair in found)
            {
                var percent = Math.Max(0, Math.Min(100, UsedPercent(pair.Value).Value));
                var poolId = AcpJson.Text(pair.Key["poolId"]) ?? "";
                var meterId = AcpJson.Text(pair.Value["meterId"]) ?? "";
                limits.Add(new EngineLimit
                {
                    Id = poolId + "/" + meterId,
                    Name = NameOf(pair.Key, pair.Value, shown > 1, found.Count(f => f.Key == pair.Key) > 1),
                    UsedPercent = percent,
                    ResetsAt = AcpJson.Date(pair.Value["resetsAt"]),
                    Level = EngineLimit.LevelOf(percent),
                });
            }
            return limits;
        }

        /// <summary>The percentage the engine tells, else the share of the limit that is used; null: neither is known.</summary>
        private static double? UsedPercent(JObject meter)
        {
            var percent = AcpJson.Number(meter["usedPercent"]);
            if (percent != null)
                return percent;
            var used = AcpJson.Number(meter["used"]);
            var limit = AcpJson.Number(meter["limit"]);
            return used != null && limit != null && limit > 0 ? used / limit * 100 : null;
        }

        /// <summary>The engine's own labels: the pool's only when several pools are shown, the meter's, else its identifier.</summary>
        private static string NameOf(JObject pool, JObject meter, bool severalPools, bool severalMeters)
        {
            var poolName = AcpJson.Text(pool["label"]) ?? AcpJson.Text(pool["poolId"]);
            var meterName = AcpJson.Text(meter["label"]) ?? (severalMeters ? AcpJson.Text(meter["meterId"]) : null);
            var parts = new[] { severalPools ? poolName : null, meterName }.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
            if (parts.Length > 0)
                return string.Join(", ", parts);
            return AcpJson.Text(pool["label"]) ?? AcpJson.Text(meter["meterId"]) ?? AcpJson.Text(pool["poolId"]) ?? "";
        }
    }
}
