using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace CodexQuotaTray.Tests
{
    internal static class DailyTokenTests
    {
        internal static DailyTokenSnapshot Sample()
        {
            DailyTokenSnapshot result = DailyTokenSnapshot.Empty(DateTime.UtcNow);
            long[] totals = { 530000, 960000, 420000, 1400000, 1050000, 2100000, 1650000 };
            for (int index = 0; index < 14; index++) result.Days[index] = new DailyTokenUsage
            {
                Date = DateTime.Now.Date.AddDays(index - 13), EndDate = DateTime.Now.Date.AddDays(index - 13), Total = totals[index % 7],
                Input = totals[index % 7] * 9 / 10, Output = totals[index % 7] / 10,
                CachedInput = totals[index % 7] * 6 / 10, ReasoningOutput = totals[index % 7] / 20
            };
            for (int index = 0; index < result.Weeks.Count; index++) result.Weeks[index].Total = totals[index % 7] * 7;
            return result;
        }

        internal static void Live()
        {
            string directory = AppDomain.CurrentDomain.BaseDirectory;
            using (DailyTokenHistory history = new DailyTokenHistory(CodexLocator.ResolveCodexHome(), Path.Combine(directory, "live-token-history.json")))
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                DailyTokenSnapshot snapshot = history.ReadNow(DateTime.UtcNow);
                Console.WriteLine("LIVE_HISTORY_SECONDS=" + watch.Elapsed.TotalSeconds);
                Console.WriteLine("LIVE_HISTORY_FILES=" + snapshot.IndexedFiles);
                Console.WriteLine(snapshot.BuildSummary());
                watch.Restart();
                history.ReadNow(DateTime.UtcNow);
                Console.WriteLine("INCREMENTAL_SCAN_SECONDS=" + watch.Elapsed.TotalSeconds);
                Render(snapshot, Path.Combine(directory, "token-dashboard-live.png"));
            }
        }

        private static string Event(DateTime local, long cumulative, long last)
        {
            return "{\"timestamp\":\"" + local.ToUniversalTime().ToString("o") +
                "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{" +
                "\"total_token_usage\":{\"input_tokens\":" + cumulative * 9 / 10 +
                ",\"cached_input_tokens\":" + cumulative / 2 + ",\"output_tokens\":" + cumulative / 10 +
                ",\"reasoning_output_tokens\":" + cumulative / 20 + ",\"total_tokens\":" + cumulative + "}," +
                "\"last_token_usage\":{\"input_tokens\":" + last * 9 / 10 + ",\"cached_input_tokens\":" + last / 2 +
                ",\"output_tokens\":" + last / 10 + ",\"reasoning_output_tokens\":" + last / 20 +
                ",\"total_tokens\":" + last + "}}}}\n";
        }

        internal static void Run(string directory)
        {
            string home = Path.Combine(Path.GetTempPath(), "DailyTokenTest-" + Guid.NewGuid().ToString("N"));
            string sessions = Path.Combine(home, "sessions");
            string archive = Path.Combine(home, "archived_sessions");
            Directory.CreateDirectory(sessions);
            Directory.CreateDirectory(archive);
            string cache = Path.Combine(home, "cache.json");
            DateTime today = DateTime.SpecifyKind(DateTime.Now.Date, DateTimeKind.Local);
            DateTime now = today.AddHours(12).ToUniversalTime();
            try
            {
                string original = Event(today.AddMonths(-4), 100, 100) + Event(today.AddSeconds(-1), 300, 200) +
                    Event(today.AddMinutes(1), 450, 150);
                string path = Path.Combine(sessions, "a.jsonl");
                File.WriteAllText(path, original, new UTF8Encoding(false));
                // Repeated snapshot and a copied fork baseline must not be summed again.
                File.AppendAllText(path, Event(today.AddMinutes(2), 450, 150));
                File.WriteAllText(Path.Combine(sessions, "fork.jsonl"), original + Event(today.AddMinutes(3), 500, 50));
                File.WriteAllText(Path.Combine(archive, "copy.jsonl"), original);
                // Missing early history: do not assign a lifetime 1000 tokens to today.
                File.WriteAllText(Path.Combine(sessions, "partial.jsonl"), Event(today.AddMinutes(4), 1000, 100));
                string pending = Event(today.AddMinutes(5), 600, 150).TrimEnd('\n');
                File.AppendAllText(path, pending);
                using (DailyTokenHistory history = new DailyTokenHistory(home, cache))
                {
                    DailyTokenSnapshot result = history.ReadNow(now);
                    Check(result.Today == 300 && result.Days[12].Total == 200 && result.Total == 500 && result.ThreeMonthTotal == 500, "date boundaries / forks / repeated snapshots");
                    Check(result.IsPartial, "incomplete baseline marker");
                    Check(history.ReadNow(now).Total == 500, "unchanged refresh");
                    File.AppendAllText(path, "\n");
                    result = history.ReadNow(now);
                    Check(result.Today == 450 && result.Total == 650, "partial final line retry");
                    Check(result.Days[13].Input == 405 && result.Days[13].Output == 45, "daily components without double-counting cache/reasoning");
                }
                using (DailyTokenHistory restarted = new DailyTokenHistory(home, cache))
                {
                    Check(restarted.ReadNow(now).Total == 650, "persistent offset cache");
                    File.AppendAllText(path, "{\"token_count\":invalid}\n" + Event(today.AddMinutes(6), 700, 100));
                    Check(restarted.ReadNow(now).Today == 550, "malformed line preserves accounting");
                    DailyTokenSnapshot later = restarted.ReadNow(now.AddDays(15));
                    Check(later.Total == 0 && later.ThreeMonthTotal == 750, "daily range expires before weekly history");
                    Check(restarted.ReadNow(now.AddMonths(4)).ThreeMonthTotal == 0, "rolling three-month range");
                }
                // File truncation is safely re-indexed rather than skipped at the old offset.
                using (DailyTokenHistory history = new DailyTokenHistory(home, null))
                {
                    history.ReadNow(now);
                    File.WriteAllText(Path.Combine(sessions, "partial.jsonl"), Event(today.AddMinutes(7), 80, 80));
                    Check(history.ReadNow(now).Today == 530, "truncated file reset");
                }
                Console.WriteLine("DAILY_TOKENS_DATE_DEDUP_INCREMENTAL_CACHE=ok");
            }
            finally { Directory.Delete(home, true); }

            Render(Sample(), Path.Combine(directory, "token-dashboard-preview.png"));
            DailyTokenSnapshot empty = Sample();
            foreach (DailyTokenUsage day in empty.Days) day.Total = 0;
            foreach (DailyTokenUsage week in empty.Weeks) week.Total = 0;
            Render(empty, Path.Combine(directory, "token-dashboard-empty.png"));
            empty.Days[13].Total = 5000000000L;
            empty.Weeks[empty.Weeks.Count - 1].Total = Int64.MaxValue / 2;
            Render(empty, Path.Combine(directory, "token-dashboard-large.png"));
            TestRanges();
            Console.WriteLine("TOKEN_DASHBOARD_NORMAL_ZERO_LARGE=ok");
        }

        internal static void Render(DailyTokenSnapshot daily, string path, string model = null)
        {
            using (Form form = new Form())
            using (TokenDashboardControl dashboard = new TokenDashboardControl())
            {
                form.ClientSize = dashboard.Size;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-10000, -10000);
                form.Controls.Add(dashboard);
                dashboard.UpdateDaily(daily);
                dashboard.SelectModel(model);
                dashboard.UpdateSession(TokenUsageTests.Sample());
                form.Show();
                Application.DoEvents();
                using (Bitmap bitmap = new Bitmap(dashboard.Width, dashboard.Height))
                {
                    dashboard.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dashboard.Size));
                    bitmap.Save(path);
                    Check(dashboard.RenderedValueCount == daily.Days.Count + daily.Weeks.Count, "all values visible without hover");
                }
                form.Hide();
            }
        }

        private static void TestRanges()
        {
            for (DateTime date = new DateTime(2024, 1, 1); date < new DateTime(2027, 1, 1); date = date.AddDays(1))
            {
                DailyTokenSnapshot range = DailyTokenSnapshot.Empty(DateTime.SpecifyKind(date.AddHours(12), DateTimeKind.Local).ToUniversalTime());
                Check(range.Days.Count == 14 && range.Days[0].Date == date.AddDays(-13), "fourteen calendar days");
                Check(range.Weeks.Count >= 13 && range.Weeks.Count <= 14, "weekly row capacity");
                Check(range.Weeks[0].Date == date.AddMonths(-3).AddDays(1) && range.Weeks[range.Weeks.Count - 1].EndDate == date, "exact three-month boundaries");
                for (int i = 1; i < range.Weeks.Count; i++)
                    Check(range.Weeks[i].Date.DayOfWeek == DayOfWeek.Monday && range.Weeks[i - 1].EndDate.AddDays(1) == range.Weeks[i].Date, "continuous Monday weeks");
            }
            Console.WriteLine("TOKEN_14_DAYS_3_MONTHS_LEAP_YEAR_BOUNDARIES=ok");
        }

        private static void Check(bool value, string detail) { if (!value) throw new Exception("Daily token test failed: " + detail); }
    }
}
