using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ChinaClock
{
    // ============================ 飞书日历 ↔ 日程行映射 ============================

    // 飞书日历事件与本地规范形日程行的双向映射。
    // 全部纯函数：无网络、无落盘、不读 Settings（时区/今天由调用方传入）——
    // --selftest 全覆盖。设计决策（v1.5）：
    //   · 同步身份 = 规范形日程行（AgendaStore.CanonicalLine，与旧表格方向同源）
    //   · 农历条目不进日历（飞书日历无农历重复；本地照常显示与提醒）
    //   · 倒数/提前N 经事件描述里的「[刻豆]」标记无损往返；一次性/跨天/每年天然可还原
    //   · 事件映射状态（eventId→行）只是加速与删除意图的载体——值对账本身幂等，
    //     状态丢失会退化为"重新采纳"，不产生重复事件
    internal static class FeishuCalMap
    {
        // 事件描述里的刻豆标记（倒数/提前N 的无损往返标识；用户在飞书端只改标题不受影响）
        public const string MarkTag = "[刻豆]";
        public const string MarkCountdown = "倒数";
        public const string MarkAdvance = "提前";

        // C2（实现实测点）：飞书全天日程 end_time.date 的语义。false=含端（结束日
        // 写当天本身，单日事件 start==end）；true=独占（写次日）。写入与回读共用
        // 此开关，实测后如需翻转只改这一处
        public const bool AllDayEndExclusive = false;

        private static DateTime AllDayEndOut(DateTime lastDay)
        {
            return AllDayEndExclusive ? lastDay.AddDays(1) : lastDay;
        }

        private static DateTime AllDayEndIn(DateTime remoteEnd)
        {
            return AllDayEndExclusive ? remoteEnd.AddDays(-1) : remoteEnd;
        }

        // ---------- 事件 → 规范形行 ----------

        // 解析事件对象（calendar/v4 events 列表项）→ 规范形日程行。返回值三种语义：
        //   规范形行        → 正常参与对账
        //   ""（空串）      → 不可管理（复杂重复规则无法用本地六种格式表达）：
        //                     事件保留不动，仅占位进状态，永不导入也永不删除
        //   null            → 当作不存在（cancelled / 无标题 / 时间不可解析），
        //                     不导入也不跟踪
        public static string EventToLine(Dictionary<string, object> ev, TimeZoneInfo zone)
        {
            if (Json.Str(ev, "status") == "cancelled") return null;
            string title = (Json.Str(ev, "summary") ?? "").Trim();
            if (title.Length == 0) return null;

            var st = Json.Obj(Json.Val(ev, "start_time"));
            if (st == null) return null;
            var et = Json.Obj(Json.Val(ev, "end_time"));
            string sDate = Json.Str(st, "date");
            string eDate = et != null ? Json.Str(et, "date") : null;
            DateTime day;
            bool timed = false;
            string time = null;
            if (!string.IsNullOrEmpty(sDate))
            {
                if (!TryDate(sDate, out day)) return null;
            }
            else
            {
                // timestamp 官方口径是秒级字符串（"1602504000"）；兼容数字字面量
                double ts = -1;
                object tv = Json.Val(st, "timestamp");
                if (tv is string)
                {
                    if (!double.TryParse((string)tv, NumberStyles.Float, CultureInfo.InvariantCulture, out ts)) ts = -1;
                }
                else ts = Json.Num(st, "timestamp", -1);
                if (ts <= 0) return null;
                DateTime utc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(ts);
                DateTime local;
                try { local = TimeZoneInfo.ConvertTimeFromUtc(utc, zone); }
                catch { return null; }
                day = local.Date;
                timed = true;
                time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
            }

            // 标记解析：仅认「[刻豆]」开头描述里的 倒数 / 提前N；用户清空描述时
            // 由对账层的标记丢失保护兜底（不降级、不震荡）
            string desc = Json.Str(ev, "description") ?? "";
            bool marked = desc.IndexOf(MarkTag, StringComparison.Ordinal) >= 0;
            bool cd = marked && desc.IndexOf(MarkCountdown, StringComparison.Ordinal) >= 0;
            int adv = 0;
            if (marked)
            {
                int ai = desc.IndexOf(MarkAdvance, StringComparison.Ordinal);
                if (ai >= 0)
                    for (int k = ai + MarkAdvance.Length; k < desc.Length && k <= ai + MarkAdvance.Length + 1; k++)
                    {
                        if (desc[k] < '0' || desc[k] > '9') break;
                        adv = adv * 10 + (desc[k] - '0');
                    }
            }

            // 重复规则：仅识别最简单的公历每年（FREQ=YEARLY[;INTERVAL=1]，无 COUNT/
            // UNTIL/BY* 附加部件）；其余规则（每周/每工作日/自定义…）本地无表达 → 不可管理
            string rec = (Json.Str(ev, "recurrence") ?? "").Trim();
            bool yearly = false;
            if (rec.Length > 0)
            {
                string rl = rec.ToUpperInvariant();
                yearly = rl.Contains("FREQ=YEARLY") && rl.IndexOf("COUNT", StringComparison.Ordinal) < 0
                    && rl.IndexOf("UNTIL", StringComparison.Ordinal) < 0
                    && rl.IndexOf("BYDAY", StringComparison.Ordinal) < 0
                    && rl.IndexOf("BYMONTHDAY", StringComparison.Ordinal) < 0
                    && rl.IndexOf("BYSETPOS", StringComparison.Ordinal) < 0
                    && rl.IndexOf("BYWEEKNO", StringComparison.Ordinal) < 0
                    && rl.IndexOf("BYYEARDAY", StringComparison.Ordinal) < 0
                    && ParseInterval(rl) <= 1;
                if (!yearly) return "";
            }

            // 跨天：全天且结束日（按写入侧同一含端语义换算）晚于开始日
            DateTime end = DateTime.MinValue;
            if (!timed && !string.IsNullOrEmpty(eDate))
            {
                DateTime e2;
                if (TryDate(eDate, out e2)) end = AllDayEndIn(e2.Date);
            }
            bool multi = !timed && end > day;

            // 组装 AgendaItem 并走 BuildLine → 与本地规范形完全同源（同一份解析/生成代码）
            AgendaItem it = new AgendaItem();
            it.Text = title;
            if (timed) it.Time = time;
            if (cd) { it.Countdown = true; it.Date = day; }
            else if (yearly)
            {
                it.SolarMonth = day.Month; it.SolarDay = day.Day;
                it.Date = day; // 发生日（运行时口径；BuildLine 的每年前缀只取月日）
            }
            else
            {
                it.Date = day;
                if (multi) it.EndDate = end;
            }
            if (adv > 0) it.AdvanceDays = adv;
            return AgendaStore.BuildLine(it);
        }

        // ---------- 规范形行 → 事件请求体 ----------

        // 规范形行 → 创建/更新日程的请求体 JSON（整段 body，调用方直接 POST/PATCH）。
        // 返回 null：农历条目（决策：跳过不同步）或解析失败——绝不往日历写垃圾。
        // today（主时区的今天）供每年条目锚定"下一次发生日"（RRULE 需要具体开始日期）
        public static string LineToEventBody(string canonicalLine, TimeZoneInfo zone, DateTime today)
        {
            AgendaItem it = AgendaStore.ParseLine(canonicalLine);
            if (it == null) return null;
            if (it.LunarMonth > 0) return null;

            DateTime startDay = it.Date;
            if (it.SolarMonth > 0)
            {
                startDay = NextOccurrence(it.SolarMonth, it.SolarDay, today);
                if (startDay == DateTime.MinValue) return null;
            }

            var sb = new StringBuilder();
            sb.Append("{\"summary\":").Append(Json.Encode(it.Text));
            string desc = DescribeMarker(it);
            if (desc.Length > 0) sb.Append(",\"description\":").Append(Json.Encode(desc));
            sb.Append(",\"need_notification\":false");

            // 时间：带时间（HH:mm）→ 秒级时间戳 + 主时区 IANA（本地无时长概念，
            // 默认 1 小时——回读只取开始时间，时长丢弃）；全天 → date（RFC3339）
            if (it.Time != null)
            {
                int hh, mm;
                if (!TryHm(it.Time, out hh, out mm)) return null;
                string iana = FeishuApi.IanaTz(zone.Id);
                long startTs = ToUnix(startDay.AddHours(hh).AddMinutes(mm), zone);
                sb.Append(",\"start_time\":{\"timestamp\":\"").Append(startTs)
                  .Append("\",\"timezone\":\"").Append(iana).Append("\"}");
                sb.Append(",\"end_time\":{\"timestamp\":\"").Append(startTs + 3600)
                  .Append("\",\"timezone\":\"").Append(iana).Append("\"}");
            }
            else
            {
                DateTime lastDay = it.EndDate > it.Date ? it.EndDate : startDay;
                sb.Append(",\"start_time\":{\"date\":\"").Append(AgendaStore.ItDate(startDay)).Append("\"}");
                sb.Append(",\"end_time\":{\"date\":\"").Append(AgendaStore.ItDate(AllDayEndOut(lastDay))).Append("\"}");
            }

            // 公历每年 → FREQ=YEARLY（按开始日期的月日每年重复；农历行上面已拦截）
            if (it.SolarMonth > 0) sb.Append(",\"recurrence\":\"FREQ=YEARLY\"");
            sb.Append("}");
            return sb.ToString();
        }

        // 事件描述标记：倒数/提前N 需要无损往返；一次性/跨天/每年天然可还原，
        // 不写标记（用户在飞书端看到的描述保持干净）
        public static string DescribeMarker(AgendaItem it)
        {
            if (it == null || (!it.Countdown && it.AdvanceDays <= 0)) return "";
            var sb = new StringBuilder(MarkTag);
            if (it.Countdown) sb.Append(MarkCountdown);
            if (it.AdvanceDays > 0) sb.Append(MarkAdvance).Append(it.AdvanceDays.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        // 每年条目的下一次发生日（≥today；02-29 平年自动跳到下一个闰年，最多隔 8 年）
        public static DateTime NextOccurrence(int month, int day, DateTime today)
        {
            for (int y = 0; y <= 8; y++)
            {
                try
                {
                    DateTime d = new DateTime(today.Year + y, month, day);
                    if (d.Date >= today.Date) return d;
                }
                catch { } // 02-29 平年：DateTime 构造抛出 → 试下一年
            }
            return DateTime.MinValue;
        }

        // ---------- 小工具（纯函数）----------

        private static bool TryDate(string s, out DateTime d)
        {
            return DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);
        }

        private static bool TryHm(string s, out int hh, out int mm)
        {
            hh = 0; mm = 0;
            int i = (s ?? "").IndexOf(':');
            if (i <= 0) return false;
            return int.TryParse(s.Substring(0, i), NumberStyles.Integer, CultureInfo.InvariantCulture, out hh)
                && int.TryParse(s.Substring(i + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out mm)
                && hh >= 0 && hh <= 23 && mm >= 0 && mm <= 59;
        }

        // 本地墙上时间 → 秒级 Unix 时间戳（按指定时区；DST 由 TimeZoneInfo 处理）
        public static long ToUnix(DateTime localDt, TimeZoneInfo zone)
        {
            DateTime utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localDt, DateTimeKind.Unspecified), zone);
            return (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        // RRULE 里的 INTERVAL=（缺省 1；解析不出按 1）
        private static int ParseInterval(string rruleUpper)
        {
            const string key = "INTERVAL=";
            int i = rruleUpper.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return 1;
            int v = 0; bool any = false;
            for (int k = i + key.Length; k < rruleUpper.Length; k++)
            {
                if (rruleUpper[k] < '0' || rruleUpper[k] > '9') break;
                v = v * 10 + (rruleUpper[k] - '0'); any = true;
            }
            return any ? v : 1;
        }
    }
}
