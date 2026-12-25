using System;
using System.Collections.Generic;
using System.Linq;

namespace ChinaClock
{
    internal static class CalendarToolbar
    {
        internal const string Default = "recent,more";
        internal const string PreviousDefault = "recent,add,more";
        internal const string LegacyDefault = "recent,add,widgets,more,today";
        internal static readonly string[] Keys = "recent,add,widgets,more,today,manager,sync,settings,birthday,countdown,quick".Split(',');
        private static readonly string[] Labels = { "近期日程", "新建", "组件", "更多", "回到今天",
            "日程管理", "订阅同步", "设置", "生日", "倒数日", "快速记" };

        internal static string Label(string key) { return Labels[Array.IndexOf(Keys, key)]; }

        // 只持久化可见入口的顺序。更多可移动，始终保留恢复入口。
        internal static string Normalize(string order)
        {
            var keys = order.Split(',').Where(k => Keys.Contains(k)).Distinct().ToList();
            if (keys.Count == 0) return Default;
            if (!keys.Contains("more")) keys.Add("more");
            return string.Join(",", keys);
        }

        internal static int Width(string key)
        {
            switch (key)
            {
                case "more": return 36;
                case "recent": return 84;
                case "add": case "widgets": return 76;
                default: return Label(key).Length * 14 + 24;
            }
        }

        internal static List<string> Visible(string order, int available, Func<int, int> scale)
        {
            var keys = Normalize(order).Split(',').ToList();
            while (keys.Count > 1 && keys.Sum(k => scale(Width(k))) + scale(6) * (keys.Count - 1) > available)
                keys.RemoveAt(keys.FindLastIndex(k => k != "more"));
            return keys;
        }
    }
}
