using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace ChinaClock
{
    internal enum QuotaEntryKind
    {
        QuotaWindow,
        Balance
    }

    internal enum QuotaHealth
    {
        Normal,
        Warning,
        Depleted,
        Stale
    }

    // 所有真实/模拟供应商最终都归一成同一模型。余额没有总量和重置时间，
    // 不与 5 小时/每周等周期额度混算百分比。SourceId 是 ProviderInstanceID 的现有代码别名。
    internal sealed class QuotaSnapshot
    {
        public string SourceId { get; private set; }
        public string ProviderInstanceId { get { return SourceId; } }
        public string SourceName { get; private set; }
        public string ProviderName { get { return SourceName; } }
        public string PlanName { get; private set; }
        public string WindowName { get; private set; }
        public QuotaEntryKind Kind { get; private set; }
        public double Remaining { get; private set; }
        public double Total { get; private set; }
        public string Unit { get; private set; }
        public DateTime ResetAtUtc { get; private set; }
        public DateTime FetchedAtUtc { get; private set; }
        public bool IsDemo { get; private set; }
        public bool IsStale { get; set; }

        public QuotaSnapshot(string providerName, string planName, string windowName,
            QuotaEntryKind kind, double remaining, double total, string unit,
            DateTime resetAtUtc, DateTime fetchedAtUtc, bool isDemo)
            : this(isDemo ? ProviderInstanceIdentity.ForDemo(providerName) : providerName, providerName, planName, windowName,
                kind, remaining, total, unit, resetAtUtc, fetchedAtUtc, isDemo) { }

        public QuotaSnapshot(string sourceId, string sourceName, string planName, string windowName,
            QuotaEntryKind kind, double remaining, double total, string unit,
            DateTime resetAtUtc, DateTime fetchedAtUtc, bool isDemo)
        {
            SourceId = sourceId ?? "";
            SourceName = sourceName ?? "";
            PlanName = planName ?? "";
            WindowName = windowName ?? "";
            Kind = kind;
            Remaining = remaining;
            Total = total;
            Unit = unit ?? "";
            ResetAtUtc = resetAtUtc;
            FetchedAtUtc = fetchedAtUtc;
            IsDemo = isDemo;
        }

        internal QuotaSnapshot Clone()
        {
            return (QuotaSnapshot)MemberwiseClone();
        }

        public double? RemainingPercent
        {
            get
            {
                if (Kind != QuotaEntryKind.QuotaWindow || Total <= 0) return null;
                return Math.Max(0.0, Math.Min(100.0, Remaining * 100.0 / Total));
            }
        }

        public QuotaHealth Health
        {
            get
            {
                if (IsStale) return QuotaHealth.Stale;
                double? percent = RemainingPercent;
                if (!percent.HasValue) return QuotaHealth.Normal;
                if (percent.Value <= 0.0) return QuotaHealth.Depleted;
                return percent.Value < Settings.QuotaWarningPercent ? QuotaHealth.Warning : QuotaHealth.Normal;
            }
        }

        public string DisplayName
        {
            get { return WindowName.Length > 0 ? WindowName : PlanName; }
        }

        public string RemainingText
        {
            get
            {
                double? percent = RemainingPercent;
                if (percent.HasValue) return percent.Value.ToString("0", CultureInfo.InvariantCulture) + "%";
                return Remaining.ToString("0.00", CultureInfo.InvariantCulture) + " " + Unit;
            }
        }

        public string ResetTimeText(DateTime utcNow)
        {
            if (Kind != QuotaEntryKind.QuotaWindow) return "账户余额";
            if (ResetAtUtc == DateTime.MinValue) return "重置时间未提供";
            string mainTime = MainClock.ConvertFromUtc(ResetAtUtc).ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);
            return ResetAtUtc <= utcNow ? mainTime + "（等待重置）" : mainTime + " 重置";
        }

        public string CountdownText(DateTime utcNow)
        {
            if (Kind != QuotaEntryKind.QuotaWindow) return "账户余额";
            if (ResetAtUtc == DateTime.MinValue) return "重置时间未提供";
            TimeSpan left = ResetAtUtc - utcNow;
            if (left <= TimeSpan.Zero) return "等待重置";
            if (left.TotalDays >= 1.0)
                return (int)left.TotalDays + " 天 " + left.Hours + " 小时后重置";
            if (left.TotalHours >= 1.0)
                return (int)left.TotalHours + " 小时 " + left.Minutes + " 分后重置";
            return Math.Max(1, left.Minutes) + " 分钟后重置";
        }
    }

    // 一个订阅是一行；同一订阅的多个额度窗口不会额外占用展示名额。
    internal sealed class QuotaSourceResult
    {
        public string SourceId { get; private set; }
        public string ProviderInstanceId { get { return SourceId; } }
        public string SourceName { get; private set; }
        public bool IsCurrent { get; private set; }
        internal string ConfigRevision { get; private set; }
        public QuotaSnapshot[] Items { get; private set; }
        public string Error { get; private set; }

        public QuotaSourceResult(QuotaSourceInfo source, QuotaSnapshot[] items, string error)
        {
            SourceId = source.Id;
            SourceName = source.Name;
            IsCurrent = source.IsCurrent;
            ConfigRevision = source.ConfigRevision;
            Items = items ?? new QuotaSnapshot[0];
            Error = error ?? "";
        }

        public QuotaSnapshot Primary { get { return QuotaDemoSource.Primary(Items); } }
        // 仅用于卡片摘要：优先五小时，其次每周；健康状态仍由 Primary 检查所有窗口。
        public QuotaSnapshot BriefPrimary { get { return QuotaDemoSource.BriefPrimary(Items); } }

        internal QuotaSourceResult StaleCopy(string error)
        {
            QuotaSourceResult copy = (QuotaSourceResult)MemberwiseClone();
            copy.Items = new QuotaSnapshot[Items.Length];
            for (int i = 0; i < Items.Length; i++) copy.Items[i] = Items[i].Clone();
            copy.MarkStale(error);
            return copy;
        }

        internal void MarkStale(string error)
        {
            Error = error ?? "查询失败，请稍后重试";
            foreach (QuotaSnapshot item in Items) item.IsStale = true;
        }
    }

    internal interface IQuotaDataSource
    {
        QuotaSourceInfo[] GetSources();
        QuotaSnapshot[] Query(QuotaSourceInfo source, DateTime utcNow);
    }

    // 网络来源在实际发请求前再次检查令牌，覆盖一次查询内可能的多次请求。
    internal interface ICancellableQuotaSource : IQuotaDataSource
    {
        QuotaSnapshot[] Query(QuotaSourceInfo source, DateTime utcNow, CancellationToken cancellation);
    }

    internal static class QuotaQuery
    {
        internal static QuotaSnapshot[] Run(IQuotaDataSource source, QuotaSourceInfo info,
            DateTime utcNow, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var cancellable = source as ICancellableQuotaSource;
            return cancellable == null ? source.Query(info, utcNow) : cancellable.Query(info, utcNow, cancellation);
        }
    }

    // 演示源只负责生成确定结构的数据，不读取任何本机账号、配置或凭据。
    internal static class QuotaDemoSource
    {
        internal sealed class Adapter : IQuotaDataSource
        {
            private int _generation;

            public QuotaSourceInfo[] GetSources()
            {
                return new[]
                {
                    QuotaSourceInfo.Demo("coding", "Demo Coding Plan", true, 0),
                    QuotaSourceInfo.Demo("wallet", "Demo Wallet", false, 1)
                };
            }

            public QuotaSnapshot[] Query(QuotaSourceInfo source, DateTime utcNow)
            {
                List<QuotaSnapshot> all = new List<QuotaSnapshot>(QuotaDemoSource.Query(utcNow, _generation++));
                return all.FindAll(delegate(QuotaSnapshot item) { return item.SourceId == source.Id; }).ToArray();
            }
        }

        public static QuotaSnapshot[] Query(DateTime utcNow, int generation)
        {
            int step = generation % 8;
            DateTime weekStart = new DateTime(utcNow.Year, utcNow.Month, utcNow.Day, 0, 0, 0, DateTimeKind.Utc);
            int daysUntilMonday = ((int)DayOfWeek.Monday - (int)utcNow.DayOfWeek + 7) % 7;
            DateTime weekReset = weekStart.AddDays(daysUntilMonday == 0 ? 7 : daysUntilMonday);
            return new[]
            {
                new QuotaSnapshot(ProviderInstanceIdentity.ForDemo("coding"), "Demo Coding Plan", "开发者套餐", "5 小时",
                    QuotaEntryKind.QuotaWindow, 72 - step, 100, "%",
                    utcNow.AddHours(2).AddMinutes(18), utcNow, true),
                new QuotaSnapshot(ProviderInstanceIdentity.ForDemo("coding"), "Demo Coding Plan", "开发者套餐", "每周",
                    // 后几档进入低额区，让演示入口也能实际验证 warning 动作。
                    QuotaEntryKind.QuotaWindow, 168 - step * 16, 500, "%",
                    weekReset, utcNow, true),
                new QuotaSnapshot(ProviderInstanceIdentity.ForDemo("wallet"), "Demo Wallet", "按量账户", "余额",
                    QuotaEntryKind.Balance, 28.60, 0, "CNY",
                    DateTime.MinValue, utcNow, true)
            };
        }

        public static QuotaSnapshot BriefPrimary(IList<QuotaSnapshot> items)
        {
            if (items == null || items.Count == 0) return null;
            QuotaSnapshot weekly = null, otherWindow = null;
            foreach (QuotaSnapshot item in items)
            {
                if (item == null || item.Kind != QuotaEntryKind.QuotaWindow) continue;
                string name = (item.WindowName ?? "").Replace(" ", "");
                if (string.Equals(name, "5小时", StringComparison.OrdinalIgnoreCase)) return item;
                if (name == "每周" && weekly == null) weekly = item;
                if (otherWindow == null) otherWindow = item;
            }
            if (weekly != null) return weekly;
            if (otherWindow != null) return otherWindow;
            return items[0];
        }

        public static QuotaSnapshot Primary(IList<QuotaSnapshot> items)
        {
            QuotaSnapshot best = null;
            double bestPercent = double.MaxValue;
            if (items == null) return null;
            foreach (QuotaSnapshot item in items)
            {
                if (item == null || item.Kind != QuotaEntryKind.QuotaWindow) continue;
                double? percent = item.RemainingPercent;
                if (!percent.HasValue || percent.Value >= bestPercent) continue;
                best = item;
                bestPercent = percent.Value;
            }
            if (best != null) return best;
            return items.Count > 0 ? items[0] : null;
        }
    }
}
