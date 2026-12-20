using System;
using System.Collections.Generic;

namespace ChinaClock
{
    internal static class CalendarReconciler
    {
        // ---------- 对账（规则表，纯函数）----------

        // 一条远端事件的对账输入
        internal struct RemoteEvent
        {
            public string Id;   // provider event identity
            public string Line; // 规范形行 / ""=不可管理
            public bool RevisionChanged;
            public bool PreventUpdate;
            public bool PreventDelete;
        }

        // 对账计划。执行顺序（引擎职责）：CreateLines 远端新建（幂等键）→
        // Patch 远端更新 → DeleteIds 远端删除；本地一次差量提交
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
        //   ③ 唯一、可关联的本地编辑 + 远端未改 → PATCH 保住事件身份
        //   ④ 双改 → 两版都保留（远端版导入本地；本地版经⑧新建为独立事件）
        //   ⑤ 单端删+对端未改 → 删除传播
        //   ⑥ 单端删+对端改 → 编辑胜过删除（改的一侧传播）
        //   ⑦ 远端新事件 → 导入本地；行已在本地则仅采纳（重装/重连自愈）
        //   ⑧ 本地新行 → 远端新建（农历/不可表达行除外）
        //   ⑨ 同一展示行对应的多个远端 ID 均保留，任何编辑和删除不猜身份
        //   ⑩ 误删守卫：待删事件 > max(5, 远端一半) 且状态非空 → 拒绝本轮
        public static CalPlan Reconcile(List<string> local, List<RemoteEvent> remote,
            Dictionary<string, string> state, bool preserveRemoteIdentity = false,
            Dictionary<string, string> trustedEdits = null)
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
            var remoteById = new Dictionary<string, RemoteEvent>();
            var remoteIdsByLine = new Dictionary<string, List<string>>();
            if (remote != null)
                foreach (RemoteEvent r in remote)
                {
                    remoteById[r.Id] = r;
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
            addedLocal.RemoveWhere(IsLocalOnlyLine);
            bool localHasNewRows = addedLocal.Count > 0;
            var removedTitles = new HashSet<string>(StringComparer.Ordinal);
            var ambiguousTitles = new HashSet<string>(StringComparer.Ordinal);
            var removedLines = new HashSet<string>(StringComparer.Ordinal);
            var duplicateLines = new HashSet<string>(StringComparer.Ordinal);
            if (localHasNewRows && state != null)
                foreach (string row in state.Values)
                {
                    if (localSet.Contains(row)) continue;
                    AgendaItem item = AgendaStore.ParseLine(row);
                    if (item == null) continue;
                    if (!removedTitles.Add(item.Text)) ambiguousTitles.Add(item.Text);
                    if (!removedLines.Add(row)) duplicateLines.Add(row);
                }

            // ---- 第一遍：按状态走查（①–⑥）----
            if (state != null)
                foreach (KeyValuePair<string, string> kv in state)
                {
                    string id = kv.Key, sv = kv.Value;
                    RemoteEvent entry;
                    bool remoteExists = remoteById.TryGetValue(id, out entry);
                    string rv = entry.Line;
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
                            string c = null;
                            if (preserveRemoteIdentity)
                                c = FindSameTitleCandidate(addedLocal, sv);
                            else if (trustedEdits == null || !trustedEdits.TryGetValue(sv, out c) || !addedLocal.Contains(c))
                                c = null;
                            bool ambiguous = remoteIdsByLine[rv].Count > 1 || (c != null &&
                                (remoteIdsByLine.ContainsKey(c) || (preserveRemoteIdentity
                                    ? ambiguousTitles.Contains(AgendaStore.ParseLine(sv).Text) : duplicateLines.Contains(sv))));
                            if (c != null && !entry.RevisionChanged && !entry.PreventUpdate && !ambiguous)
                            {
                                plan.PatchIds.Add(id);
                                plan.PatchLines.Add(c);
                                plan.NewState[id] = c;
                                addedLocal.Remove(c);
                            }
                            else if (!entry.RevisionChanged && !entry.PreventDelete && !ambiguous && !localHasNewRows)
                            {
                                plan.DeleteIds.Add(id); // ⑤ 本地已删 → 删除传播
                            }
                            else
                            {
                                // The row format cannot establish which item was renamed, or
                                // represent all remote properties. Retain both versions.
                                plan.NewState[id] = rv;
                                if (known.Add(rv)) plan.AddLocal.Add(rv);
                            }
                        }
                    }
                    else
                    {
                        // 标记丢失保护：远端把倒数/提前N 事件的描述清空（飞书端编辑会带出
                        // 描述），反推行只剩日期+标题 → 视为未改，保留本地富格式，防降级震荡
                        if (!preserveRemoteIdentity && localSet.Contains(sv) && rv == WithoutMarker(sv))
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
                    if ((state != null && state.ContainsKey(r.Id)) || plan.NewState.ContainsKey(r.Id))
                        continue; // 第一遍已处理，包括已计划删除的事件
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
            // An adopted row or a successful partial write is already present remotely.
            var retained = new HashSet<string>(plan.NewState.Values, StringComparer.Ordinal);
            addedLocal.ExceptWith(retained);
            plan.RemoveLocal.RemoveAll(retained.Contains);
            foreach (string c in addedLocal)
            {
                plan.CreateLines.Add(c);
                plan.Uploaded++;
            }

            // 待删 id 从状态里移除。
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

        private static string FindSameTitleCandidate(HashSet<string> addedLocal, string oldLine)
        {
            AgendaItem oldIt = AgendaStore.ParseLine(oldLine);
            if (oldIt == null) return null;
            string found = null;
            foreach (string c in addedLocal)
            {
                if (IsLocalOnlyLine(c)) continue;
                AgendaItem it = AgendaStore.ParseLine(c);
                if (it == null || it.Text != oldIt.Text) continue;
                if (found != null) return null; // 多候选不猜
                found = c;
            }
            return found;
        }

        internal static bool SameSchedule(AgendaItem left, AgendaItem right)
        {
            return left.Yearly == right.Yearly && left.Countdown == right.Countdown && left.AdvanceDays == right.AdvanceDays
                && left.Time == right.Time && left.EndDate == right.EndDate
                && (left.Yearly ? left.SolarMonth == right.SolarMonth && left.SolarDay == right.SolarDay : left.Date == right.Date);
        }

        // 农历和本地提醒、重复规则不上传，避免远端将其展开成普通单次日程。
        internal static bool IsLocalOnlyLine(string line)
        {
            AgendaItem it = AgendaStore.ParseLine(line);
            return it != null && (it.LunarMonth > 0 || it.LocalRule);
        }
    }
}
