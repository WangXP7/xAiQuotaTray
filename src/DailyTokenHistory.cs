using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace CodexQuotaTray
{
    internal sealed class DailyTokenUsage
    {
        public DateTime Date;
        public DateTime EndDate;
        public long Input, CachedInput, Output, ReasoningOutput, Total;
        public int MissingFields;
    }

    internal sealed class DailyTokenSnapshot
    {
        public List<DailyTokenUsage> Days = new List<DailyTokenUsage>();
        public List<DailyTokenUsage> Weeks = new List<DailyTokenUsage>();
        public const string UnknownModel = "未知模型";
        public Dictionary<string, DailyTokenSnapshot> Models = new Dictionary<string, DailyTokenSnapshot>(StringComparer.Ordinal);
        public bool IsLoading, IsPartial;
        public int IndexedFiles, TotalFiles;
        public DateTime UpdatedAtUtc;
        public long Total { get { return Days.Sum(day => day.Total); } }
        public long ThreeMonthTotal { get { return Weeks.Sum(week => week.Total); } }
        public long Today { get { return Days.Count == 0 ? 0 : Days[Days.Count - 1].Total; } }
        public string BuildSummary()
        {
            return "本机近 14 天每日 Token（按请求记录时间，非账户账单）\r\n" +
                String.Join("\r\n", Days.Select(day => day.Date.ToString("yyyy-MM-dd") + ": " +
                    TokenFormatting.Exact(day.Total)).ToArray()) +
                "\r\n近 3 个月每周 Token（周一至周日，首尾按实际范围）\r\n" +
                String.Join("\r\n", Weeks.Select(week => week.Date.ToString("yyyy-MM-dd") + "～" +
                    week.EndDate.ToString("yyyy-MM-dd") + ": " + TokenFormatting.Exact(week.Total)).ToArray()) +
                (Models.Count == 0 ? "" : "\r\n按日志模型统计（今日 / 14 天 / 3 个月）\r\n" +
                    String.Join("\r\n", Models.OrderByDescending(pair => pair.Value.ThreeMonthTotal).Select(pair =>
                        pair.Key + ": " + TokenFormatting.Exact(pair.Value.Today) + " / " +
                        TokenFormatting.Exact(pair.Value.Total) + " / " + TokenFormatting.Exact(pair.Value.ThreeMonthTotal)).ToArray())) +
                (IsLoading ? "\r\n历史索引进行中" : "") + (IsPartial ? "\r\n部分记录不可用或缺少基线" : "");
        }

        public static DateTime RangeStart(DateTime today) { return today.Date.AddMonths(-3).AddDays(1); }
        public static DailyTokenSnapshot Empty(DateTime now)
        {
            DailyTokenSnapshot result = new DailyTokenSnapshot { UpdatedAtUtc = now };
            DateTime today = now.ToLocalTime().Date;
            for (int index = 13; index >= 0; index--)
                result.Days.Add(new DailyTokenUsage { Date = today.AddDays(-index), EndDate = today.AddDays(-index) });
            DateTime start = RangeStart(today);
            DateTime monday = start.AddDays(-((int)start.DayOfWeek + 6) % 7);
            for (DateTime week = monday; week <= today; week = week.AddDays(7))
                result.Weeks.Add(new DailyTokenUsage { Date = week < start ? start : week,
                    EndDate = week.AddDays(6) > today ? today : week.AddDays(6) });
            return result;
        }
    }

    // Cache stores counters and timestamps only, never prompts or tool outputs.
    internal sealed class TokenHistoryCache
    {
        public int Version = 4;
        public string Home;
        public Dictionary<string, TokenHistoryFile> Files = new Dictionary<string, TokenHistoryFile>();
    }
    internal sealed class TokenHistoryFile
    {
        public long Offset, Length, WriteTicks;
        public TokenCounts Previous;
        public string Model;
        public bool Partial;
        public long PartialUtcTicks;
        public List<TokenHistoryEvent> Events = new List<TokenHistoryEvent>();
    }
    internal sealed class TokenHistoryEvent
    {
        public string Key;
        public string Model;
        public long UtcTicks;
        public long Input, CachedInput, Output, ReasoningOutput, Total;
        public int MissingFields;
    }

    internal sealed class DailyTokenHistory : IDisposable
    {
        private readonly string _home, _cachePath;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
        private TokenHistoryCache _cache;
        private Timer _timer;
        private int _running;
        private volatile bool _disposed;
        public event Action<DailyTokenSnapshot> Changed;

        public DailyTokenHistory() : this(CodexLocator.ResolveCodexHome(), Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexQuotaTray", "token-history-v4.json")) { }

        internal DailyTokenHistory(string home, string cachePath)
        {
            _home = home;
            _cachePath = cachePath;
            _cache = new TokenHistoryCache { Home = home };
            try
            {
                if (!String.IsNullOrEmpty(cachePath) && File.Exists(cachePath))
                {
                    TokenHistoryCache loaded = _json.Deserialize<TokenHistoryCache>(File.ReadAllText(cachePath));
                    if (loaded != null && loaded.Version == 4 && loaded.Files != null &&
                        String.Equals(loaded.Home, home, StringComparison.OrdinalIgnoreCase) &&
                        loaded.Files.Values.All(file => file != null && file.Offset >= 0 && file.Length >= 0 && file.Events != null &&
                            file.Events.All(item => item != null && item.Key != null && item.UtcTicks >= 0 &&
                                item.UtcTicks <= DateTime.MaxValue.Ticks && item.Total >= 0))) _cache = loaded;
                }
            }
            catch { /* A bad cache can always be rebuilt from read-only session logs. */ }
            _cache.Files = new Dictionary<string, TokenHistoryFile>(_cache.Files, StringComparer.OrdinalIgnoreCase);
        }

        public void Start()
        {
            if (_timer == null && !_disposed) _timer = new Timer(Scan, null, 0, 15000);
        }

        private void Scan(object unused)
        {
            if (_disposed || Interlocked.Exchange(ref _running, 1) != 0) return;
            try { Publish(ReadNow(DateTime.UtcNow)); }
            catch
            {
                DailyTokenSnapshot previous = Build(DateTime.UtcNow);
                previous.IsPartial = true;
                Publish(previous);
            }
            finally { Interlocked.Exchange(ref _running, 0); }
        }

        internal DailyTokenSnapshot ReadNow(DateTime now)
        {
            List<FileInfo> files = new List<FileInfo>();
            bool failed = false;
            foreach (string folder in new[] { "sessions", "archived_sessions" })
            {
                try
                {
                    string root = Path.Combine(_home ?? "", folder);
                    if (Directory.Exists(root)) files.AddRange(Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories).Select(path => new FileInfo(path)));
                    else if (folder == "sessions") failed = true;
                }
                catch { failed = true; }
            }
            files = files.OrderByDescending(file => file.LastWriteTimeUtc).ToList();
            DateTime cutoff = DailyTokenSnapshot.RangeStart(now.ToLocalTime().Date);
            foreach (TokenHistoryFile cached in _cache.Files.Values)
            {
                cached.Events.RemoveAll(item => new DateTime(item.UtcTicks, DateTimeKind.Utc).ToLocalTime().Date < cutoff);
                if (cached.PartialUtcTicks < cutoff.ToUniversalTime().Ticks) cached.Partial = false;
            }
            int indexed = 0;
            DateTime lastPublish = DateTime.MinValue;
            foreach (FileInfo file in files)
            {
                if (_disposed) break;
                TokenHistoryFile cached;
                if (!_cache.Files.TryGetValue(file.FullName, out cached))
                    _cache.Files[file.FullName] = cached = new TokenHistoryFile();
                try
                {
                    if (file.Length < cached.Offset || (file.Length == cached.Length &&
                        cached.WriteTicks != 0 && cached.WriteTicks != file.LastWriteTimeUtc.Ticks))
                        _cache.Files[file.FullName] = cached = new TokenHistoryFile();
                    if (cached.Offset < file.Length) ReadFile(file, cached, cutoff);
                    cached.Length = file.Length;
                    cached.WriteTicks = file.LastWriteTimeUtc.Ticks;
                }
                catch { failed = true; }
                indexed++;
                if (DateTime.UtcNow - lastPublish > TimeSpan.FromSeconds(2))
                {
                    DailyTokenSnapshot progress = Build(now);
                    progress.IsLoading = indexed < files.Count;
                    progress.IndexedFiles = indexed;
                    progress.TotalFiles = files.Count;
                    Publish(progress);
                    lastPublish = DateTime.UtcNow;
                }
            }
            DailyTokenSnapshot result = Build(now);
            result.IsPartial |= failed;
            result.IsLoading = _disposed;
            result.IndexedFiles = indexed;
            result.TotalFiles = files.Count;
            if (!_disposed) SaveCache();
            return result;
        }

        private void ReadFile(FileInfo file, TokenHistoryFile cached, DateTime cutoff)
        {
            using (FileStream stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (MemoryStream line = new MemoryStream())
            {
                stream.Seek(cached.Offset, SeekOrigin.Begin);
                byte[] buffer = new byte[64 * 1024];
                long position = cached.Offset;
                bool oversized = false;
                int read;
                // Keep the initial file length stable; appended data belongs to the next scan.
                long end = file.Length;
                while (!_disposed && position < end && (read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, end - position))) > 0)
                {
                    int start = 0;
                    while (start < read)
                    {
                        int newline = Array.IndexOf(buffer, (byte)'\n', start, read - start);
                        int count = (newline < 0 ? read : newline) - start;
                        if (!oversized && line.Length + count <= 256 * 1024) line.Write(buffer, start, count);
                        else oversized = true;
                        if (newline < 0) break;
                        string text = Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length);
                        if (!oversized) ParseLine(text, cached, cutoff);
                        else if (text.IndexOf("\"turn_context\"", StringComparison.Ordinal) >= 0) cached.Model = null;
                        cached.Offset = position + newline + 1;
                        line.SetLength(0);
                        oversized = false;
                        start = newline + 1;
                    }
                    position += read;
                }
                // Offset stops at the last newline, so a partial JSON record is retried later.
            }
        }

        private void ParseLine(string line, TokenHistoryFile file, DateTime cutoff)
        {
            bool context = line.IndexOf("\"turn_context\"", StringComparison.Ordinal) >= 0;
            if (!context && line.IndexOf("\"token_count\"", StringComparison.Ordinal) < 0 &&
                line.IndexOf("\"task_started\"", StringComparison.Ordinal) < 0) return;
            try
            {
                var root = _json.DeserializeObject(line) as IDictionary<string, object>;
                var payload = Get(root, "payload") as IDictionary<string, object>;
                if (Convert.ToString(Get(root, "type")) == "turn_context")
                {
                    // A fresh context replaces the model, including missing fields: never carry an old guess forward.
                    file.Model = NormalizeModel(Get(payload, "model"));
                    return;
                }
                if (Convert.ToString(Get(root, "type")) == "event_msg" && Convert.ToString(Get(payload, "type")) == "task_started")
                {
                    file.Model = null;
                    return;
                }
                if (Convert.ToString(Get(root, "type")) != "event_msg" || Convert.ToString(Get(payload, "type")) != "token_count") return;
                DateTime timestamp;
                if (!DateTime.TryParse(Convert.ToString(Get(root, "timestamp")), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out timestamp)) { MarkPartial(file, DateTime.UtcNow); return; }
                TokenUsageSnapshot usage = TokenUsageSnapshot.Parse(Get(payload, "info"), timestamp);
                if (usage == null || !usage.Total.Total.HasValue) return;
                TokenCounts total = usage.Total, previous = file.Previous;
                if (previous != null && total.Total == previous.Total) return;
                bool reset = previous == null || total.Total < previous.Total;
                TokenCounts delta;
                if (reset)
                {
                    // A first cumulative snapshot may contain inherited history: count only its last request.
                    delta = usage.Last;
                    if (delta == null || !delta.Total.HasValue) { MarkPartial(file, timestamp); file.Previous = total; return; }
                    if (previous == null && total.Total > delta.Total) MarkPartial(file, timestamp);
                }
                else delta = new TokenCounts
                {
                    Total = total.Total - previous.Total,
                    Input = Difference(total.Input, previous.Input), CachedInput = Difference(total.CachedInput, previous.CachedInput),
                    Output = Difference(total.Output, previous.Output), ReasoningOutput = Difference(total.ReasoningOutput, previous.ReasoningOutput)
                };
                file.Previous = total;
                if (timestamp.ToLocalTime().Date < cutoff || delta.Total <= 0) return;
                string key = timestamp.Ticks + ":" + total.Total + ":" + total.Input + ":" + total.Output +
                    ":" + total.CachedInput + ":" + total.ReasoningOutput;
                file.Events.Add(new TokenHistoryEvent
                {
                    Key = key, Model = file.Model, UtcTicks = timestamp.Ticks, Total = delta.Total ?? 0,
                    Input = delta.Input ?? 0, CachedInput = delta.CachedInput ?? 0,
                    Output = delta.Output ?? 0, ReasoningOutput = delta.ReasoningOutput ?? 0,
                    MissingFields = (delta.Input.HasValue ? 0 : 1) | (delta.CachedInput.HasValue ? 0 : 2) |
                        (delta.Output.HasValue ? 0 : 4) | (delta.ReasoningOutput.HasValue ? 0 : 8)
                });
            }
            catch { if (context) file.Model = null; MarkPartial(file, DateTime.UtcNow); }
        }

        private DailyTokenSnapshot Build(DateTime now)
        {
            DailyTokenSnapshot result = DailyTokenSnapshot.Empty(now);
            DateTime today = now.ToLocalTime().Date;
            // The same timestamp + cumulative counters copied by forks/archives counts once.
            Dictionary<string, TokenHistoryEvent> unique = new Dictionary<string, TokenHistoryEvent>();
            Dictionary<string, string> models = new Dictionary<string, string>();
            HashSet<string> conflicts = new HashSet<string>();
            foreach (TokenHistoryFile file in _cache.Files.Values)
            {
                result.IsPartial |= file.Partial && file.PartialUtcTicks >= DailyTokenSnapshot.RangeStart(today).ToUniversalTime().Ticks;
                foreach (TokenHistoryEvent item in file.Events)
                {
                    TokenHistoryEvent existing;
                    string knownModel;
                    models.TryGetValue(item.Key, out knownModel);
                    if (!String.IsNullOrEmpty(item.Model) && !conflicts.Contains(item.Key))
                    {
                        if (knownModel != null && knownModel != item.Model) { models[item.Key] = null; conflicts.Add(item.Key); }
                        else models[item.Key] = item.Model;
                    }
                    // Prefer the conservative delta if a truncated copy has a different baseline.
                    if (!unique.TryGetValue(item.Key, out existing) || item.Total < existing.Total) unique[item.Key] = item;
                }
            }
            foreach (TokenHistoryEvent item in unique.Values)
            {
                DateTime date = new DateTime(item.UtcTicks, DateTimeKind.Utc).ToLocalTime().Date;
                if (date < DailyTokenSnapshot.RangeStart(today) || date > today) continue;
                AddToPeriods(result, item, date, today);
                string model;
                models.TryGetValue(item.Key, out model);
                model = model ?? DailyTokenSnapshot.UnknownModel;
                DailyTokenSnapshot byModel;
                if (!result.Models.TryGetValue(model, out byModel)) result.Models[model] = byModel = DailyTokenSnapshot.Empty(now);
                AddToPeriods(byModel, item, date, today);
            }
            return result;
        }

        private static void Add(DailyTokenUsage target, TokenHistoryEvent item)
        {
            target.Total += item.Total; target.Input += item.Input; target.CachedInput += item.CachedInput;
            target.Output += item.Output; target.ReasoningOutput += item.ReasoningOutput;
            target.MissingFields |= item.MissingFields;
        }

        private static void AddToPeriods(DailyTokenSnapshot target, TokenHistoryEvent item, DateTime date, DateTime today)
        {
            int index = (date - today.AddDays(-13)).Days;
            if (index >= 0 && index < target.Days.Count) Add(target.Days[index], item);
            DailyTokenUsage week = target.Weeks.Find(period => date >= period.Date && date <= period.EndDate);
            if (week != null) Add(week, item);
        }

        private static string NormalizeModel(object value)
        {
            string model = value as string;
            if (String.IsNullOrWhiteSpace(model)) return null;
            model = model.Trim();
            return model.Length <= 120 && !model.Any(Char.IsControl) ? model : null;
        }

        private void SaveCache()
        {
            if (String.IsNullOrEmpty(_cachePath)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_cachePath));
                string temp = _cachePath + ".tmp";
                File.WriteAllText(temp, _json.Serialize(_cache), new UTF8Encoding(false));
                if (File.Exists(_cachePath)) File.Replace(temp, _cachePath, null);
                else File.Move(temp, _cachePath);
            }
            catch { /* Read-only source remains authoritative if local cache saving is unavailable. */ }
        }

        private void Publish(DailyTokenSnapshot snapshot)
        {
            Action<DailyTokenSnapshot> handler = Changed;
            if (!_disposed && handler != null) handler(snapshot);
        }
        private static object Get(IDictionary<string, object> value, string key)
        {
            object result;
            return value != null && value.TryGetValue(key, out result) ? result : null;
        }
        private static long? Difference(long? current, long? previous)
        {
            return current.HasValue && previous.HasValue ? (long?)Math.Max(0, current.Value - previous.Value) : null;
        }
        private static void MarkPartial(TokenHistoryFile file, DateTime timestamp)
        {
            file.Partial = true;
            file.PartialUtcTicks = Math.Max(file.PartialUtcTicks, timestamp.ToUniversalTime().Ticks);
        }
        public void Dispose()
        {
            _disposed = true;
            if (_timer != null) _timer.Dispose();
        }
    }
}
