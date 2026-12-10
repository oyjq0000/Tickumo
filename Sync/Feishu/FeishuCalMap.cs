using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ChinaClock
{
    // ============================ 日历 ↔ 日程行映射 + 对账（纯函数层，C2） ============================

    // 飞书日历事件与本地规范形日程行的双向映射，以及按值对账的规则表。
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

        // ---------- 对账（规则表，纯函数）----------

        // 一条远端事件的对账输入
        internal struct RemoteEvent
        {
            public string Id;   // event_id
            public string Line; // EventToLine 结果：规范形行 / ""=不可管理
        }

        // 对账计划。执行顺序（引擎职责）：CreateLines 远端新建（幂等键）→
        // Patch 远端更新 → DeleteIds 远端删除；本地一次 ReplaceAll 提交
        // （local − RemoveLocal + AddLocal）；状态以 NewState+新建所得 id 落盘
        internal sealed class CalPlan
        {
            public readonly List<string> CreateLines = new List<string>(); // 远端新建（本地新增行）
            public readonly List<string> PatchIds = new List<string>();    // 远端更新（③ 同标题判编辑）
            public readonly List<string> PatchLines = new List<string>();  //   与 PatchIds 平行
            public readonly List<string> DeleteIds = new List<string>();   // 远端删除（⑤传播/⑨去重）
            public readonly List<string> RemoveLocal = new List<string>(); // 本地移除（远端已删/已改）
            public readonly List<string> AddLocal = new List<string>();    // 本地新增（远端导入/回传）
            public readonly Dictionary<string, string> NewState = new Dictionary<string, string>(); // eventId → 行（""=不可管理）
            public bool GuardTripped;   // ⑩ 误删守卫：拒绝执行本轮
            public int Imported;        // ⑦ 远端导入条数（状态文本）
            public int Uploaded;        // ⑧ 新建上传条数
            public int DeletedCount { get { return DeleteIds.Count; } }
        }

        // 对账规则表（v1.5 决策，与旧表格方向「宁多勿丢」哲学一致）：
        //   ① 两端未改 → 同步（状态保持）
        //   ② 远端改+本地未改 → 本地采纳
        //   ③ 本地"编辑"（同标题候选唯一）+远端未改 → 远端 PATCH（保住事件身份）
        //   ④ 双改 → 两版都保留（远端版导入本地；本地版经⑧新建为独立事件）
        //   ⑤ 单端删+对端未改 → 删除传播
        //   ⑥ 单端删+对端改 → 编辑胜过删除（改的一侧传播）
        //   ⑦ 远端新事件 → 导入本地；行已在本地则仅采纳（重装/重连自愈）
        //   ⑧ 本地新行 → 远端新建（农历/不可表达行除外）
        //   ⑨ 远端同值重复事件 → 留 id 最小者，删余
        //   ⑩ 误删守卫：待删事件 > max(5, 远端一半) 且状态非空 → 拒绝本轮
        public static CalPlan Reconcile(List<string> local, List<RemoteEvent> remote,
            Dictionary<string, string> state)
        {
            var plan = new CalPlan();
            var localSet = new HashSet<string>(local ?? new List<string>());
            var known = new HashSet<string>(localSet); // localSet ∪ AddLocal（防重复导入/新建）

            // 状态值集合（非空=被管理的行；""=不可管理占位）
            var stateVals = new HashSet<string>();
            int managedCount = 0;
            if (state != null)
                foreach (KeyValuePair<string, string> kv in state)
                {
                    if (kv.Value.Length > 0) { stateVals.Add(kv.Value); managedCount++; }
                }

            // 远端索引
            var remoteById = new Dictionary<string, string>();
            var remoteIdsByLine = new Dictionary<string, List<string>>();
            if (remote != null)
                foreach (RemoteEvent r in remote)
                {
                    remoteById[r.Id] = r.Line;
                    if (r.Line.Length > 0)
                    {
                        List<string> l;
                        if (!remoteIdsByLine.TryGetValue(r.Line, out l)) { l = new List<string>(); remoteIdsByLine[r.Line] = l; }
                        l.Add(r.Id);
                    }
                }

            // 本地新增候选 = L − 状态值（农历行永不进日历：决策，剔除；⑦③⑧ 逐步消费）
            var addedLocal = new HashSet<string>(localSet);
            addedLocal.ExceptWith(stateVals);
            addedLocal.RemoveWhere(IsLunarLine);

            // ---- 第一遍：按状态走查（①–⑥）----
            if (state != null)
                foreach (KeyValuePair<string, string> kv in state)
                {
                    string id = kv.Key, sv = kv.Value;
                    string rv;
                    bool remoteExists = remoteById.TryGetValue(id, out rv);
                    if (!remoteExists)
                    {
                        // 远端事件没了（用户在手机上删除）
                        if (sv.Length == 0) continue; // 不可管理占位：随手丢弃
                        if (localSet.Contains(sv))
                        {
                            plan.RemoveLocal.Add(sv);        // ⑤ 本地未改 → 删除传播
                        }
                        // 本地已删/已编辑（sv ∉ L）：编辑胜过删除——编辑版经⑧新建；
                        // 纯删除则两端一致。两种情况状态都不再保留该 id
                        continue;
                    }
                    if (sv.Length == 0)
                    {
                        // 不可管理事件仍在：状态保持；用户改成了可表达的形式 → 按新事件导入
                        if (rv.Length > 0 && known.Add(rv)) plan.AddLocal.Add(rv);
                        plan.NewState[id] = rv;
                        continue;
                    }
                    if (rv.Length == 0)
                    {
                        // 被管理的行被改成了复杂重复规则：接受远端变更——本地旧行移除，
                        // 事件保留为不可管理（不删用户在手机上建的重复规则）
                        if (localSet.Contains(sv)) plan.RemoveLocal.Add(sv);
                        plan.NewState[id] = "";
                        continue;
                    }
                    if (rv == sv)
                    {
                        if (localSet.Contains(sv))
                        {
                            plan.NewState[id] = sv; // ① 同步
                        }
                        else
                        {
                            // ③/⑤ 本地删除或编辑（sv ∉ L）：同标题候选唯一 → 判编辑 PATCH，
                            // 否则判删除传播
                            string c = FindEditCandidate(addedLocal, sv);
                            if (c != null)
                            {
                                plan.PatchIds.Add(id);
                                plan.PatchLines.Add(c);
                                plan.NewState[id] = c;
                                addedLocal.Remove(c);
                            }
                            else
                            {
                                plan.DeleteIds.Add(id); // ⑤ 本地已删 → 删除传播
                            }
                        }
                    }
                    else
                    {
                        // 标记丢失保护：远端把倒数/提前N 事件的描述清空（飞书端编辑会带出
                        // 描述），反推行只剩日期+标题 → 视为未改，保留本地富格式，防降级震荡
                        if (localSet.Contains(sv) && rv == WithoutMarker(sv))
                        {
                            plan.NewState[id] = sv; // 当作 ① 同步
                            continue;
                        }
                        // ②/④/⑥ 远端已改
                        plan.NewState[id] = rv;
                        if (localSet.Contains(sv))
                        {
                            plan.RemoveLocal.Add(sv); // ② 本地未改 → 采纳远端版
                            if (known.Add(rv)) plan.AddLocal.Add(rv);
                        }
                        else
                        {
                            // ④/⑥ 本地也改了（或已删）→ 两版都保留/编辑胜过删除：
                            // 远端版导入本地；本地版（若有）经⑧新建为独立事件
                            if (known.Add(rv)) plan.AddLocal.Add(rv);
                        }
                    }
                }

            // ---- 第二遍：不在状态里的远端事件（⑦ 新事件 / 采纳）----
            if (remote != null)
                foreach (RemoteEvent r in remote)
                {
                    if (plan.NewState.ContainsKey(r.Id)) continue; // 第一遍已定
                    if (r.Line.Length == 0) { plan.NewState[r.Id] = ""; continue; } // 不可管理：占位
                    plan.NewState[r.Id] = r.Line;
                    if (known.Add(r.Line))
                    {
                        plan.AddLocal.Add(r.Line);
                        plan.Imported++;
                    }
                    // 行已在本地（重装/重连）：仅采纳进状态，不导入不新建
                }

            // ---- 第三遍：剩余本地新增（⑧ 新建上传）----
            foreach (string c in addedLocal)
            {
                plan.CreateLines.Add(c);
                plan.Uploaded++;
            }

            // ---- ⑨ 同值重复事件：留 id 最小者（稳定），删余 ----
            foreach (KeyValuePair<string, List<string>> kv in remoteIdsByLine)
            {
                List<string> ids = kv.Value;
                if (ids.Count <= 1) continue;
                ids.Sort(StringComparer.Ordinal);
                for (int i = 1; i < ids.Count; i++)
                    if (!plan.DeleteIds.Contains(ids[i])) plan.DeleteIds.Add(ids[i]);
            }

            // 待删 id 从状态里移除（⑤传播/⑨去重的出口）
            foreach (string did in plan.DeleteIds) plan.NewState.Remove(did);

            // ---- ⑩ 误删守卫（疑似列表截断信号；引擎据此触发一次远端复核，见 SyncOnce）----
            // 状态非空且本轮删除动作（远端删事件 + 本地删行）超过 max(5, 远端一半)，
            // 或远端一个事件都没有却要删本地行 → 高度疑似事件列表被截断/日历被清空。
            // 注意：手机端批量清理日程也会命中同一信号（值信号无法区分两者），
            // 因此这里只是"待确认"，引擎复核两次读取一致后照常放行——绝不永久卡死正常使用
            int remoteCount = remote == null ? 0 : remote.Count;
            plan.GuardTripped = managedCount > 0
                && (plan.DeleteIds.Count + plan.RemoveLocal.Count > Math.Max(5, remoteCount / 2)
                    || (remoteCount == 0 && plan.RemoveLocal.Count > 0));
            return plan;
        }

        // 标记丢失保护配套（纯函数）：去掉倒数/提前N 前缀后的规范形——远端描述被清空时
        // 反推行恰等于它，即"只是标记丢了"
        internal static string WithoutMarker(string canonicalLine)
        {
            AgendaItem it = AgendaStore.ParseLine(canonicalLine);
            if (it == null) return canonicalLine;
            if (!it.Countdown && it.AdvanceDays <= 0) return canonicalLine;
            AgendaItem c = new AgendaItem();
            c.Date = it.Date; c.EndDate = it.EndDate;
            c.SolarMonth = it.SolarMonth; c.SolarDay = it.SolarDay;
            c.LunarMonth = it.LunarMonth; c.LunarDay = it.LunarDay;
            c.Text = it.Text; c.Time = it.Time;
            return AgendaStore.BuildLine(c);
        }

        // ③ 编辑判定（保守启发式）：新增候选里找"同标题"的行——改日期/时间而标题不变
        // 是最常见编辑，判为编辑（PATCH 保住事件身份）；标题也变了 → 删除+新建（数据
        // 不丢，只多一次事件重建）。候选唯一才判编辑，多个同标题候选不猜
        internal static string FindEditCandidate(HashSet<string> addedLocal, string oldLine)
        {
            AgendaItem oldIt = AgendaStore.ParseLine(oldLine);
            if (oldIt == null) return null;
            string found = null;
            foreach (string c in addedLocal)
            {
                if (IsLunarLine(c)) continue;
                AgendaItem it = AgendaStore.ParseLine(c);
                if (it == null || it.Text != oldIt.Text) continue;
                if (found != null) return null; // 多候选不猜
                found = c;
            }
            return found;
        }

        // 农历行判定（永不进日历的行）
        internal static bool IsLunarLine(string line)
        {
            AgendaItem it = AgendaStore.ParseLine(line);
            return it != null && it.LunarMonth > 0;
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
