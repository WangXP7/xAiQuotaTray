using System;
using System.Collections.Generic;
using System.Globalization;

namespace CodexQuotaTray
{
    internal sealed class TokenCounts
    {
        public long? Input;
        public long? CachedInput;
        public long? Output;
        public long? ReasoningOutput;
        public long? Total;

        public static TokenCounts Parse(object value)
        {
            IDictionary<string, object> fields = value as IDictionary<string, object>;
            if (fields == null) return null;
            TokenCounts counts = new TokenCounts
            {
                Input = Number(fields, "input_tokens"),
                CachedInput = Number(fields, "cached_input_tokens"),
                Output = Number(fields, "output_tokens"),
                ReasoningOutput = Number(fields, "reasoning_output_tokens"),
                Total = Number(fields, "total_tokens")
            };
            if (!counts.Total.HasValue && counts.Input.HasValue && counts.Output.HasValue &&
                counts.Input.Value <= Int64.MaxValue - counts.Output.Value)
                counts.Total = counts.Input.Value + counts.Output.Value;
            return counts.Total.HasValue || counts.Input.HasValue || counts.Output.HasValue ? counts : null;
        }

        private static long? Number(IDictionary<string, object> fields, string key)
        {
            object value;
            long number;
            return fields.TryGetValue(key, out value) && value != null &&
                Int64.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out number) && number >= 0
                ? (long?)number : null;
        }
    }

    internal sealed class TokenUsageSnapshot
    {
        public TokenCounts Total;
        public TokenCounts Last;
        public DateTime ObservedAtUtc;

        public static TokenUsageSnapshot Parse(object info, DateTime timestamp)
        {
            IDictionary<string, object> fields = info as IDictionary<string, object>;
            if (fields == null) return null;
            object total, last;
            fields.TryGetValue("total_token_usage", out total);
            fields.TryGetValue("last_token_usage", out last);
            TokenCounts counts = TokenCounts.Parse(total);
            if (counts == null) return null;
            return new TokenUsageSnapshot { Total = counts, Last = TokenCounts.Parse(last), ObservedAtUtc = timestamp };
        }

        public string BuildSummary()
        {
            return "会话 Token（" + ObservedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") + "）\r\n" +
                "累计 " + TokenFormatting.Exact(Total.Total) + "；输入 " + TokenFormatting.Exact(Total.Input) +
                "（其中缓存 " + TokenFormatting.Exact(Total.CachedInput) + "）；输出 " + TokenFormatting.Exact(Total.Output) +
                "（其中推理 " + TokenFormatting.Exact(Total.ReasoningOutput) + "）\r\n最近请求 " +
                TokenFormatting.Exact(Last == null ? null : Last.Total) + " Token；非账户总用量或剩余额度。";
        }
    }

    internal static class TokenFormatting
    {
        public static string Compact(long? value)
        {
            if (!value.HasValue) return "--";
            if (value >= 1000000000) return (value.Value / 1000000000d).ToString("0.00", CultureInfo.InvariantCulture) + "B";
            if (value >= 1000000) return (value.Value / 1000000d).ToString("0.00", CultureInfo.InvariantCulture) + "M";
            if (value >= 1000) return (value.Value / 1000d).ToString("0.00", CultureInfo.InvariantCulture) + "K";
            return value.Value.ToString(CultureInfo.InvariantCulture);
        }

        public static string Exact(long? value)
        {
            return value.HasValue ? value.Value.ToString("N0", CultureInfo.InvariantCulture) : "未返回";
        }
    }
}
