using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Web.Script.Serialization;

namespace CodexQuotaTray.Tests
{
    internal static class QuotaDisplayTests
    {
        public static void Run(string directory)
        {
            DateTime now = DateTime.UtcNow;
            CheckSelection(100, 52, 54, "5h", 100, "5h", 100, now);
            CheckSelection(null, 52, 54, "1w", 52, "1w", 52, now);
            CheckSelection(0, 52, 54, "5h", 0, "GPT reserve", 54, now);
            CheckSelection(100, 0, 54, "1w", 0, "GPT reserve", 54, now);
            CheckSelection(null, 0, 54, "1w", 0, "GPT reserve", 54, now);
            CheckSelection(0, 52, 0, "5h", 0, "5h", 0, now);
            CheckSelection(0, 0, 0, "1w", 0, "1w", 0, now);
            CheckSelection(0, 52, null, "5h", 0, "5h", 0, now);
            CheckSelection(100, null, null, "5h", 100, "5h", 100, now);
            CheckSelection(null, null, 54, "额度", null, "额度", null, now);
            TestRecoveryAndCache(now);
            TestProWeeklyOnly(now);
            TestReserveParsing(now);
            TestAlerts(now);
            TestReserveColors();
            RenderRotationPreview(Path.Combine(directory, "reserve-rotation-preview.png"), now);
            Console.WriteLine("QUOTA_DISPLAY_POLICY=10_cases_passed");
        }

        private static void CheckSelection(int? five, int? week, int? reserve,
            string firstLabel, int? firstPercent, string nextLabel, int? nextPercent, DateTime now)
        {
            QuotaDisplayState state = new QuotaDisplayState();
            state.Update(Snapshot(five, week, reserve, now));
            Check(state.Select(now), firstLabel, firstPercent);
            Check(state.Select(now.AddSeconds(4.9)), firstLabel, firstPercent);
            Check(state.Select(now.AddSeconds(5)), nextLabel, nextPercent);
            Check(state.Select(now.AddSeconds(10)), firstLabel, firstPercent);
        }

        private static void TestRecoveryAndCache(DateTime now)
        {
            QuotaDisplayState state = new QuotaDisplayState();
            state.Update(Snapshot(0, 52, 54, now));
            state.Select(now);
            // Ordinary polling must not reset the five-second rotation.
            state.Update(Snapshot(0, 52, 53, now.AddSeconds(4)));
            Check(state.Select(now.AddSeconds(5)), "GPT reserve", 53);
            state.Update(Snapshot(null, 51, null, now.AddSeconds(6)));
            Check(state.Select(now.AddSeconds(6)), "GPT reserve", 53);
            if (!state.Reserve.IsCached(now.AddSeconds(6)) || !state.FiveHour.FromCache || state.Week.FromCache)
                throw new Exception("Missing fields were not retained as individual cached values.");
            state.Update(Snapshot(100, 51, 53, now.AddSeconds(7)));
            Check(state.Select(now.AddSeconds(7)), "5h", 100);
            if (state.FiveHour.FromCache || state.Reserve.FromCache)
                throw new Exception("Live recovery did not clear cached flags.");
            if (!state.FiveHour.IsCached(now.AddMinutes(11)))
                throw new Exception("Old quota did not become cached.");

            QuotaSnapshot pro = Snapshot(null, 48, 53, now.AddSeconds(8));
            pro.PlanType = "pro";
            state.Update(pro);
            Check(state.Select(now.AddSeconds(8)), "1w", 48);
            pro = Snapshot(60, 48, 53, now.AddSeconds(9));
            pro.PlanType = "pro";
            state.Update(pro);
            Check(state.Select(now.AddSeconds(9)), "1w", 48);
            Console.WriteLine("QUOTA_CACHE_RECOVERY_AND_PLAN_CHANGE=ok");
        }

        private static void TestProWeeklyOnly(DateTime now)
        {
            foreach (string plan in new[] { "pro", "Pro", "business", "team", "enterprise" })
            {
                QuotaDisplayState state = new QuotaDisplayState();
                state.Update(Snapshot(95, 70, 54, now));
                QuotaSnapshot snapshot = Snapshot(95, 68, 54, now.AddSeconds(1));
                snapshot.PlanType = plan;
                state.Update(snapshot);
                Check(state.Select(now), "1w", 68);
                Check(state.Select(now.AddSeconds(5)), "1w", 68);
                if (state.FiveHour != null || state.Summary(now, false).Contains("5h"))
                    throw new Exception("Pro leaked five-hour quota into display.");
                snapshot = Snapshot(95, 0, 54, now.AddSeconds(2));
                snapshot.PlanType = plan;
                state.Update(snapshot);
                Check(state.Select(now.AddSeconds(2)), "GPT reserve", 54);
                Check(state.Select(now.AddSeconds(7)), "GPT reserve", 54);
                Check(state.Select(now.AddSeconds(12)), "GPT reserve", 54);
                snapshot = Snapshot(100, 0, 54, now.AddSeconds(3));
                snapshot.IsFallback = true;
                state.Update(snapshot);
                if (!state.WeeklyOnlyPlan || state.FiveHour != null)
                    throw new Exception("Old Plus cache restored five-hour quota for Pro.");
                snapshot = Snapshot(null, 40, 54, now.AddSeconds(4));
                snapshot.PlanType = plan;
                state.Update(snapshot);
                Check(state.Select(now.AddSeconds(4)), "1w", 40);
                snapshot = Snapshot(90, null, 54, now.AddSeconds(5));
                snapshot.PlanType = plan;
                state.Update(snapshot);
                Check(state.Select(now.AddSeconds(5)), "1w", 40);
                if (!state.Week.FromCache) throw new Exception("Pro lost weekly cache.");
                state.Update(Snapshot(80, 40, 54, now.AddSeconds(6)));
                Check(state.Select(now.AddSeconds(6)), "5h", 80);
            }
            Console.WriteLine("PRO_WEEKLY_ONLY_NO_5H_FIXED_RESERVE=ok");
        }

        private static void TestReserveParsing(DateTime now)
        {
            const string json = "{\"rateLimits\":{\"limitId\":\"codex\",\"planType\":\"plus\",\"primary\":{\"usedPercent\":48,\"windowDurationMins\":10080},\"secondary\":{\"usedPercent\":100,\"windowDurationMins\":300}},\"rateLimitsByLimitId\":{\"codex\":{\"limitId\":\"codex\",\"primary\":{\"usedPercent\":48,\"windowDurationMins\":10080}},\"unrelated\":{\"limitId\":\"unrelated\",\"primary\":{\"usedPercent\":99,\"windowDurationMins\":10080}},\"base_model_inference\":{\"limitName\":\"gpt-reserve\",\"primary\":{\"usedPercent\":46,\"windowDurationMins\":10080}}}}";
            QuotaSnapshot snapshot = QuotaJsonParser.ParseAppServerResult(
                new JavaScriptSerializer().DeserializeObject(json) as IDictionary<string, object>, now);
            QuotaDisplayState state = new QuotaDisplayState();
            state.Update(snapshot);
            if (state.FiveHour.Remaining != 0 || state.Week.Remaining != 52 || state.Reserve.Remaining != 54)
                throw new Exception("Reserve was confused with another weekly bucket.");
            Console.WriteLine("RESERVE_BUCKET_PARSING=ok");
        }

        private static void TestAlerts(DateTime now)
        {
            QuotaAlertGate gate = new QuotaAlertGate();
            QuotaDisplayState state = new QuotaDisplayState();
            state.Update(Snapshot(100, 19, 54, now));
            Check(state.Select(now), "5h", 100);
            if (!gate.ShouldAlert(state, now, false)) throw new Exception("Hidden low weekly quota did not alert.");
            state.Update(Snapshot(0, 10, 54, now.AddMinutes(1)));
            state.Select(now.AddMinutes(1));
            state.Select(now.AddMinutes(1).AddSeconds(5));
            if (gate.ShouldAlert(state, now.AddMinutes(1).AddSeconds(5), false))
                throw new Exception("Rotation or another low quota bypassed the ten-minute cooldown.");
            state.Update(Snapshot(0, 10, 54, now.AddMinutes(10)));
            if (!gate.ShouldAlert(state, now.AddMinutes(10), false))
                throw new Exception("Changed threshold did not alert after cooldown.");
            if (gate.ShouldAlert(state, now.AddMinutes(20), false))
                throw new Exception("Unchanged quota repeated its alert.");
            QuotaAlertGate offlineGate = new QuotaAlertGate();
            state.Update(Snapshot(0, 10, 54, now));
            if (offlineGate.ShouldAlert(state, now, true)) throw new Exception("Disconnected data triggered an alert.");
            Console.WriteLine("QUOTA_ALERT_10_MINUTES=ok");
        }

        private static void TestReserveColors()
        {
            foreach (int percent in new[] { 0, 10, 30, 54, 99, 100 })
            foreach (bool offline in new[] { false, true })
            using (Icon icon = IconRenderer.Create(percent, false, offline, true))
            using (Bitmap bitmap = icon.ToBitmap())
            {
                int yellowPixels = 0;
                for (int y = 2; y < 14; y++)
                for (int x = 1; x < 15; x++)
                {
                    Color pixel = bitmap.GetPixel(x, y);
                    if (pixel.R > 210 && pixel.G > 175 && pixel.B < 100) yellowPixels++;
                }
                if (yellowPixels == 0 || bitmap.GetPixel(2, 2).ToArgb() != IconRenderer.ReserveBackground.ToArgb())
                    throw new Exception("Reserve color mismatch: percent=" + percent + ", offline=" + offline +
                        ", yellowPixels=" + yellowPixels + ", background=" + bitmap.GetPixel(2, 2));
                Color border = bitmap.GetPixel(0, 8);
                if (offline && border.R < 90) throw new Exception("Offline reserve has no border indicator.");
            }
            Console.WriteLine("RESERVE_YELLOW_AND_OFFLINE_BORDER=ok");
        }

        private static void RenderRotationPreview(string path, DateTime now)
        {
            QuotaDisplayState state = new QuotaDisplayState();
            state.Update(Snapshot(0, 52, 54, now));
            using (Bitmap canvas = new Bitmap(540, 162))
            using (Graphics graphics = Graphics.FromImage(canvas))
            using (Font font = new Font("Segoe UI", 10))
            {
                graphics.Clear(Color.FromArgb(42, 46, 54));
                for (int i = 0; i < 3; i++)
                {
                    QuotaDisplayValue value = state.Select(now.AddSeconds(i == 0 ? 0 : 5));
                    bool offline = i == 2;
                    using (Icon icon = IconRenderer.Create(value.Remaining, false, offline, value.IsReserve))
                    using (Bitmap bitmap = icon.ToBitmap())
                    {
                        graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                        graphics.PixelOffsetMode = PixelOffsetMode.Half;
                        graphics.DrawImage(bitmap, new Rectangle(i * 180 + 48, 15, 80, 80));
                        graphics.DrawImageUnscaled(bitmap, i * 180 + 80, 108);
                        graphics.DrawString(i == 0 ? "0s: 5h = 0" :
                            (offline ? "Reserve (cached)" : "5s: Reserve = 54"), font, Brushes.White, i * 180 + 18, 135);
                    }
                }
                canvas.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        private static void Check(QuotaDisplayValue value, string label, int? percent)
        {
            if (value.Label != label || value.Remaining != percent)
                throw new Exception("Expected " + label + " " + percent + ", got " + value.Label + " " + value.Remaining);
        }

        internal static QuotaSnapshot Snapshot(int? five, int? week, int? reserve, DateTime now)
        {
            return new QuotaSnapshot
            {
                PlanType = "plus", LimitId = "codex", FetchedAtUtc = now, ObservedAtUtc = now,
                SourceName = "测试数据",
                Primary = Window(five, 300), Secondary = Window(week, 10080),
                AdditionalBuckets = reserve.HasValue ? new List<QuotaBucketInfo>
                {
                    new QuotaBucketInfo { LimitId = "base_model_inference", LimitName = "gpt-reserve",
                        Primary = Window(reserve, 10080) }
                } : new List<QuotaBucketInfo>()
            };
        }

        private static QuotaWindowInfo Window(int? remaining, long minutes)
        {
            return remaining.HasValue ? new QuotaWindowInfo
            {
                UsedPercent = 100 - remaining.Value, WindowMinutes = minutes,
                ResetsAtUnix = 1900000000 + minutes
            } : null;
        }
    }
}
