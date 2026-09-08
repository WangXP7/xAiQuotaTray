using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace CodexQuotaTray.Tests
{
    internal static class SparkIsolationTests
    {
        internal static void Run(DateTime now)
        {
            const string spark = "{\"limitId\":\"codex_bengalfox\",\"limitName\":\"GPT-5.3-Codex-Spark\",\"planType\":\"pro\",\"primary\":{\"usedPercent\":0,\"windowDurationMins\":300},\"secondary\":{\"usedPercent\":0,\"windowDurationMins\":10080}}";
            QuotaSnapshot snapshot = Parse("{\"rateLimits\":" + spark + ",\"rateLimitsByLimitId\":{\"codex_bengalfox\":" + spark + ",\"codex\":{\"primary\":{\"usedPercent\":28,\"windowDurationMins\":10080}}}}", now);
            QuotaDisplayState state = new QuotaDisplayState();
            state.Update(snapshot);
            Check(state.FiveHour == null && state.Week.Remaining == 72 && state.Select(now).Label == "1w", "Spark legacy cannot replace canonical general quota");
            Check(state.SparkFiveHour.Remaining == 100 && state.SparkWeek.Remaining == 100, "independent Spark windows");
            QuotaSnapshot onlySpark = Parse("{\"rateLimits\":" + spark + "}", now);
            state.Update(onlySpark);
            Check(state.Select(now).Remaining == 72 && state.Week.FromCache, "missing general quota retained as cache");
            QuotaDisplayState fresh = new QuotaDisplayState();
            fresh.Update(onlySpark);
            Check(!fresh.Select(now).Remaining.HasValue && fresh.FiveHour == null, "Spark only means unknown general quota");
            state.Update(snapshot);
            Check(!state.Week.FromCache, "live recovery clears cached state");
            QuotaSnapshot healthy = QuotaDisplayTests.Snapshot(80, 72, 54, now);
            healthy.PlanType = "pro";
            healthy.AdditionalBuckets.Add(new QuotaBucketInfo { LimitId = "codex_bengalfox",
                Primary = new QuotaWindowInfo { UsedPercent = 100, WindowMinutes = 300 } });
            state.Update(healthy);
            Check(state.Select(now).Remaining == 80 && state.AlertKey(now) == "", "depleted Spark cannot affect tray or alert");
            healthy.Primary.UsedPercent = 100;
            healthy.AdditionalBuckets[1].Primary.UsedPercent = 0;
            state.Update(healthy);
            Check(state.Select(now).Remaining == 0 && state.Select(now.AddSeconds(5)).IsReserve, "Spark cannot mask depleted common 5h");
            healthy.Secondary.UsedPercent = 100;
            healthy.Primary.UsedPercent = 0;
            state.Update(healthy);
            Check(state.Select(now).Label == "1w" && state.Select(now).Remaining == 0, "empty week wins over healthy 5h and Spark");
            state.Update(QuotaDisplayTests.Snapshot(null, 72, 54, now));
            Check(state.SparkFiveHour == null, "plan change clears stale independent cache");
            string session = "{\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"rate_limits\":{\"limit_id\":\"codex_bengalfox\",\"primary\":{\"used_percent\":0,\"window_minutes\":300}}}}";
            QuotaSnapshot fallback = QuotaJsonParser.ParseSessionEvent(new JavaScriptSerializer().DeserializeObject(session) as IDictionary<string, object>, now);
            Check(fallback.FiveHourWindow == null && fallback.SparkBucket != null && !fallback.DisplayRemainingPercent.HasValue, "session fallback cannot promote Spark");
            QuotaSnapshot other = Parse("{\"rateLimitsByLimitId\":{\"unknown_product\":{\"primary\":{\"usedPercent\":0,\"windowDurationMins\":300}}}}", now);
            Check(other.FiveHourWindow == null && !other.DisplayRemainingPercent.HasValue, "unknown product cannot become common quota");
            Console.WriteLine("SPARK_GENERAL_TRAY_ALERT_CACHE_ISOLATION=ok");
        }
        private static QuotaSnapshot Parse(string json, DateTime now)
        {
            return QuotaJsonParser.ParseAppServerResult(new JavaScriptSerializer().DeserializeObject(json) as IDictionary<string, object>, now);
        }
        private static void Check(bool value, string detail) { if (!value) throw new Exception("Spark isolation: " + detail); }
    }
}
