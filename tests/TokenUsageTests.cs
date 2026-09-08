using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Web.Script.Serialization;

namespace CodexQuotaTray.Tests
{
    internal static class TokenUsageTests
    {
        private static DateTime _eventTime;
        internal static TokenUsageSnapshot Sample()
        {
            return TokenUsageSnapshot.Parse(new JavaScriptSerializer().DeserializeObject(Info(1234567)), DateTime.UtcNow);
        }

        private static string Info(long total)
        {
            return "{\"total_token_usage\":{\"input_tokens\":" + (total - 10000) +
                ",\"cached_input_tokens\":100000,\"output_tokens\":10000,\"reasoning_output_tokens\":7000,\"total_tokens\":" +
                total + "},\"last_token_usage\":{\"input_tokens\":10000,\"output_tokens\":2000,\"total_tokens\":12000}}";
        }

        private static string Event(string type, string extra)
        {
            _eventTime = _eventTime.AddMilliseconds(1);
            return "{\"timestamp\":\"" + _eventTime.ToString("o") +
                "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"" + type + "\"" + extra + "}}\n";
        }

        internal static void Run()
        {
            // Distinct timestamps keep latest-session assertions independent of Windows clock resolution.
            _eventTime = DateTime.UtcNow.AddSeconds(-1);
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            TokenUsageSnapshot value = Sample();
            Check(value.Total.Total == 1234567 && value.Total.CachedInput == 100000 &&
                value.Total.ReasoningOutput == 7000 && value.Last.Total == 12000, "Field mapping");
            TokenCounts missing = TokenCounts.Parse(serializer.DeserializeObject("{\"input_tokens\":100,\"output_tokens\":50}"));
            Check(missing.Total == 150 && missing.CachedInput == null && missing.ReasoningOutput == null, "Unknown and subtotal semantics");
            Check(TokenCounts.Parse(serializer.DeserializeObject("{\"total_tokens\":-1}")) == null, "Invalid count");
            Check(TokenUsageSnapshot.Parse(null, DateTime.UtcNow) == null, "Missing info");
            Check(TokenFormatting.Compact(null) == "--" && TokenFormatting.Compact(0) == "0" &&
                TokenFormatting.Compact(1234567) == "1.23M" && TokenFormatting.Exact(1234567) == "1,234,567", "Formatting");

            string originalHome = Environment.GetEnvironmentVariable("CODEX_HOME");
            string home = Path.Combine(Path.GetTempPath(), "QuotaTokenTest-" + Guid.NewGuid().ToString("N"));
            string sessions = Path.Combine(home, "sessions");
            Directory.CreateDirectory(sessions);
            try
            {
                Environment.SetEnvironmentVariable("CODEX_HOME", home);
                string path = Path.Combine(sessions, "rollout-test.jsonl");
                string started = Event("task_started", ",\"turn_id\":\"tokens-1\",\"started_at\":" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                string usage = Event("token_count", ",\"info\":" + Info(5000000000L));
                File.WriteAllText(path, started + usage + usage);
                MethodInfo scan = typeof(CodexTaskMonitor).GetMethod("ReadCurrentTasks", BindingFlags.Instance | BindingFlags.NonPublic);
                using (CodexTaskMonitor monitor = new CodexTaskMonitor())
                {
                    IList<CodexTaskInfo> tasks = (IList<CodexTaskInfo>)scan.Invoke(monitor, null);
                    Check(tasks.Count == 1 && tasks[0].TokenUsage.Total.Total == 5000000000L, "64-bit and repeated snapshots not summed");
                    File.AppendAllText(path, Event("token_count", ",\"info\":null") + "{partial\n");
                    tasks = (IList<CodexTaskInfo>)scan.Invoke(monitor, null);
                    Check(tasks[0].TokenUsage.Total.Total == 5000000000L, "Keep latest valid snapshot");
                    File.AppendAllText(path, Event("token_count", ",\"info\":" + Info(5000010000L)));
                    tasks = (IList<CodexTaskInfo>)scan.Invoke(monitor, null);
                    Check(tasks[0].TokenUsage.Total.Total == 5000010000L, "Live update");
                    string parallel = Path.Combine(sessions, "rollout-parallel.jsonl");
                    File.WriteAllText(parallel, started.Replace("tokens-1", "tokens-2") + Event("token_count", ",\"info\":" + Info(25000)));
                    tasks = (IList<CodexTaskInfo>)scan.Invoke(monitor, null);
                    Check(tasks.Count == 2 && tasks[0].TokenUsage != null && tasks[1].TokenUsage != null, "Parallel task attribution");
                    File.AppendAllText(path, Event("task_complete", ",\"turn_id\":\"tokens-1\""));
                    File.AppendAllText(parallel, Event("task_complete", ",\"turn_id\":\"tokens-2\""));
                    tasks = (IList<CodexTaskInfo>)scan.Invoke(monitor, null);
                    Check(tasks.Count == 0, "Completed tasks removed");
                    TokenUsageSnapshot retained = (TokenUsageSnapshot)typeof(CodexTaskMonitor).GetField("_latestTokenUsage", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(monitor);
                    Check(retained != null && retained.Total.Total == 25000, "Recent session retained after completion");
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("CODEX_HOME", originalHome);
                Directory.Delete(home, true);
            }
            Console.WriteLine("TOKEN_USAGE_FIELDS_CACHE_PARALLEL_64BIT=ok");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Token usage: " + message);
        }
    }
}
