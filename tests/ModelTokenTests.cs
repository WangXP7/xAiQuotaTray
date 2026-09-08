using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace CodexQuotaTray.Tests
{
    internal static class ModelTokenTests
    {
        private static string Context(string model)
        {
            return "{\"type\":\"turn_context\",\"payload\":{\"model\":" + (model == null ? "null" : "\"" + model + "\"") + "}}\n";
        }
        private static string Event(DateTime date, long total, long last)
        {
            return "{\"timestamp\":\"" + date.ToUniversalTime().ToString("o") + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"total_token_usage\":{\"total_tokens\":" + total + "},\"last_token_usage\":{\"total_tokens\":" + last + "}}}}\n";
        }
        internal static void Run(string directory)
        {
            string home = Path.Combine(Path.GetTempPath(), "ModelTokenTest-" + Guid.NewGuid().ToString("N"));
            string sessions = Path.Combine(home, "sessions");
            Directory.CreateDirectory(sessions);
            string path = Path.Combine(sessions, "main.jsonl"), cache = Path.Combine(home, "cache.json");
            DateTime today = DateTime.SpecifyKind(DateTime.Now.Date, DateTimeKind.Local);
            DateTime now = today.AddHours(12).ToUniversalTime();
            string a = Event(today.AddMinutes(1), 450, 150);
            string b = Event(today.AddMinutes(6), 830, 100);
            try
            {
                File.WriteAllText(path, Event(today.AddDays(-20), 100, 100) + Context("model-a") +
                    Event(today.AddDays(-1), 300, 200) + a + Context("model-b") + Event(today.AddMinutes(3), 650, 200) +
                    Event(today.AddMinutes(3.5), 650, 200) + "{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\"}}\n" +
                    Event(today.AddMinutes(4), 700, 50) + Context(null) + Event(today.AddMinutes(5), 730, 30) + Context("model-b") + b,
                    new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(sessions, "unknown-copy.jsonl"), a);
                using (DailyTokenHistory history = new DailyTokenHistory(home, cache))
                {
                    DailyTokenSnapshot result = history.ReadNow(now);
                    Check(result.ThreeMonthTotal == 830 && result.Total == 730 && result.Today == 530, "overall totals unchanged");
                    Check(result.Models["model-a"].Total == 350 && result.Models["model-b"].Total == 300, "per-event deltas follow model switches");
                    Check(result.Models[DailyTokenSnapshot.UnknownModel].ThreeMonthTotal == 180, "missing context stays unknown");
                    Check(result.Models["model-a"].Today == 150, "copied unknown baseline resolves to known model without double count");
                    CheckSums(result);
                }
                using (DailyTokenHistory restarted = new DailyTokenHistory(home, cache))
                {
                    File.AppendAllText(path, Event(today.AddMinutes(7), 930, 100));
                    DailyTokenSnapshot result = restarted.ReadNow(now);
                    Check(result.Models["model-b"].Total == 400, "incremental cache retains last context model");
                    File.WriteAllText(Path.Combine(sessions, "conflict.jsonl"), Context("model-c") + b);
                    result = restarted.ReadNow(now);
                    Check(result.ThreeMonthTotal == 930 && result.Models["model-b"].Total == 300 &&
                        result.Models[DailyTokenSnapshot.UnknownModel].ThreeMonthTotal == 280, "conflicting fork model is unknown, not double counted");
                    File.AppendAllText(path, "{\"type\":\"turn_context\",invalid}\n" + Event(today.AddMinutes(8), 950, 20));
                    result = restarted.ReadNow(now);
                    Check(result.Models[DailyTokenSnapshot.UnknownModel].ThreeMonthTotal == 300, "malformed context clears stale model");
                    CheckSums(result);
                    TestFilter(result, directory);
                }
                string oldCache = File.ReadAllText(cache).Replace("\"Version\":4", "\"Version\":3");
                File.WriteAllText(cache, oldCache);
                using (DailyTokenHistory upgraded = new DailyTokenHistory(home, cache)) CheckSums(upgraded.ReadNow(now));
                Console.WriteLine("MODEL_TOKEN_SWITCH_UNKNOWN_FORK_CACHE_FILTER=ok");
            }
            finally { Directory.Delete(home, true); }
        }
        private static void CheckSums(DailyTokenSnapshot result)
        {
            Check(result.Models.Values.Sum(x => x.ThreeMonthTotal) == result.ThreeMonthTotal, "model totals conserve overall total");
            for (int i = 0; i < result.Days.Count; i++) Check(result.Models.Values.Sum(x => x.Days[i].Total) == result.Days[i].Total, "daily model conservation");
            for (int i = 0; i < result.Weeks.Count; i++) Check(result.Models.Values.Sum(x => x.Weeks[i].Total) == result.Weeks[i].Total, "weekly model conservation");
        }
        private static void TestFilter(DailyTokenSnapshot data, string directory)
        {
            using (TokenDashboardControl control = new TokenDashboardControl())
            {
                control.UpdateDaily(data);
                Check(control.FilteredHistory == data, "all models default");
                control.SelectModel("model-b");
                Check(control.FilteredHistory == data.Models["model-b"], "filter affects metrics and both charts");
                control.UpdateDaily(data);
                Check(control.SelectedModel == "model-b", "refresh preserves selection");
                control.SelectModel(DailyTokenSnapshot.UnknownModel);
                Check(control.FilteredHistory.Today == 200, "unknown model can be filtered");
                control.SelectModel(null);
                Check(control.FilteredHistory == data, "all models can be restored");
            }
            DailyTokenTests.Render(data, Path.Combine(directory, "token-model-filter-preview.png"), "model-b");
        }
        private static void Check(bool value, string detail) { if (!value) throw new Exception("Model Token: " + detail); }
    }
}
