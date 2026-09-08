using System;
using System.Collections.Generic;

namespace CodexQuotaTray
{
    internal sealed class QuotaDisplayValue
    {
        public string Label;
        public int? Remaining;
        public bool Unlimited;
        public bool IsReserve;
        public bool FromCache;
        public DateTime ObservedAtUtc;
        public DateTime? ResetLocalTime;

        public bool IsCached(DateTime now)
        {
            return FromCache || (ObservedAtUtc != DateTime.MinValue &&
                now - ObservedAtUtc > TimeSpan.FromMinutes(10));
        }

        public string PercentText
        {
            get { return Unlimited ? "∞" : (Remaining.HasValue ? Remaining.Value.ToString() + "%" : "--"); }
        }
    }

    // Presentation retains each missing window independently; missing never means zero.
    internal sealed class QuotaDisplayState
    {
        public QuotaDisplayValue FiveHour { get; private set; }
        public QuotaDisplayValue Week { get; private set; }
        public QuotaDisplayValue Reserve { get; private set; }
        public QuotaDisplayValue SparkFiveHour { get; private set; }
        public QuotaDisplayValue SparkWeek { get; private set; }
        private QuotaDisplayValue _other;
        private string _planType;
        private string _rotationKey;
        private DateTime _rotationStartedUtc;

        public string PlanType { get { return _planType; } }

        public void Update(QuotaSnapshot snapshot)
        {
            if (snapshot == null) return;
            if (!String.IsNullOrEmpty(_planType) && !String.IsNullOrEmpty(snapshot.PlanType) &&
                !String.Equals(_planType, snapshot.PlanType, StringComparison.OrdinalIgnoreCase))
            {
                FiveHour = Week = Reserve = _other = null;
                SparkFiveHour = SparkWeek = null;
                _rotationKey = null;
            }
            if (!String.IsNullOrEmpty(snapshot.PlanType)) _planType = snapshot.PlanType;

            FiveHour = UpdateWindow(FiveHour, "5h", snapshot.FiveHourWindow, snapshot);
            Week = UpdateWindow(Week, "1w", snapshot.OneWeekWindow, snapshot);
            QuotaBucketInfo spark = snapshot.SparkBucket;
            SparkFiveHour = UpdateWindow(SparkFiveHour, "Spark 5h", spark == null ? null : spark.FindWindow(300), snapshot);
            SparkWeek = UpdateWindow(SparkWeek, "Spark 1w", spark == null ? null : spark.FindWindow(10080), snapshot);
            QuotaBucketInfo reserve = snapshot.ReserveBucket;
            if (reserve != null && (reserve.DisplayRemainingPercent.HasValue || reserve.IsUnlimited))
            {
                QuotaWindowInfo limiting = reserve.Primary;
                if (limiting == null || (reserve.Secondary != null &&
                    reserve.Secondary.RemainingPercent < limiting.RemainingPercent))
                    limiting = reserve.Secondary;
                Reserve = MakeValue("GPT reserve", reserve.DisplayRemainingPercent,
                    reserve.IsUnlimited, true, limiting, snapshot);
            }
            else if (Reserve != null) Reserve.FromCache = true;

            if (snapshot.DisplayRemainingPercent.HasValue || snapshot.IsUnlimited)
                _other = MakeValue("额度", snapshot.DisplayRemainingPercent, snapshot.IsUnlimited,
                    false, null, snapshot);
            else if (_other != null) _other.FromCache = true;
        }

        public QuotaDisplayValue Select(DateTime now)
        {
            QuotaDisplayValue main = MainValue;
            bool rotate = main.Remaining == 0 && Reserve != null &&
                (Reserve.Remaining > 0 || Reserve.Unlimited);
            string key = main.Label + (rotate ? ":reserve" : ":fixed");
            if (!String.Equals(key, _rotationKey, StringComparison.Ordinal))
            {
                _rotationKey = key;
                _rotationStartedUtc = now;
            }
            if (rotate && ((long)Math.Max(0, (now - _rotationStartedUtc).TotalSeconds) / 5) % 2 == 1)
                return Reserve;
            return main;
        }

        private QuotaDisplayValue MainValue
        {
            get
            {
                // A depleted week blocks the main allowance even after the 5h reset.
                if (Week != null && Week.Remaining == 0) return Week;
                if (FiveHour != null) return FiveHour;
                if (Week != null) return Week;
                return _other ?? new QuotaDisplayValue { Label = "额度" };
            }
        }

        public string Summary(DateTime now, bool disconnected)
        {
            return Describe("5h", FiveHour, now, disconnected) + " · " +
                Describe("1w", Week, now, disconnected) + " · " +
                Describe("Reserve", Reserve, now, disconnected);
        }

        public string AlertKey(DateTime now)
        {
            List<string> parts = new List<string>();
            foreach (QuotaDisplayValue value in new[] { FiveHour, Week, Reserve })
            {
                if (value == null || value.IsCached(now) || !value.Remaining.HasValue || value.Remaining > 20)
                    continue;
                int threshold = value.Remaining == 0 ? 0 :
                    (value.Remaining <= 5 ? 5 : (value.Remaining <= 10 ? 10 : 20));
                parts.Add(value.Label + ":" + threshold.ToString() + ":" +
                    (value.ResetLocalTime.HasValue ? value.ResetLocalTime.Value.Ticks.ToString() : ""));
            }
            return String.Join("|", parts.ToArray());
        }

        private static string Describe(string label, QuotaDisplayValue value, DateTime now, bool disconnected)
        {
            return label + " " + (value == null ? "--" : value.PercentText) +
                (value != null && (disconnected || value.IsCached(now)) ? "缓存" : "");
        }

        private static QuotaDisplayValue UpdateWindow(QuotaDisplayValue previous, string label,
            QuotaWindowInfo window, QuotaSnapshot snapshot)
        {
            if (window != null)
                return MakeValue(label, window.RemainingPercent, false, false, window, snapshot);
            if (previous != null) previous.FromCache = true;
            return previous;
        }

        private static QuotaDisplayValue MakeValue(string label, int? remaining, bool unlimited,
            bool reserve, QuotaWindowInfo window, QuotaSnapshot snapshot)
        {
            return new QuotaDisplayValue
            {
                Label = label, Remaining = remaining, Unlimited = unlimited, IsReserve = reserve,
                FromCache = snapshot.IsFallback,
                ObservedAtUtc = snapshot.ObservedAtUtc == DateTime.MinValue ? snapshot.FetchedAtUtc : snapshot.ObservedAtUtc,
                ResetLocalTime = window == null ? null : window.ResetLocalTime
            };
        }
    }

    internal sealed class QuotaAlertGate
    {
        private string _lastKey;
        private DateTime _lastAlertUtc = DateTime.MinValue;

        public bool ShouldAlert(QuotaDisplayState state, DateTime now, bool disconnected)
        {
            if (disconnected) return false;
            string key = state.AlertKey(now);
            if (String.IsNullOrEmpty(key)) { _lastKey = null; return false; }
            if (key == _lastKey || now - _lastAlertUtc < TimeSpan.FromMinutes(10)) return false;
            _lastKey = key;
            _lastAlertUtc = now;
            return true;
        }
    }
}
