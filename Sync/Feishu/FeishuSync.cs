using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace ChinaClock
{
    // F3/R3a：同步错误分类。持久化两份：文本（Settings.FeishuLastError）与分类名
    //（Settings.FeishuLastErrorKind，枚举名字符串）——界面判断"是否提供修复按钮"
    // 优先读持久化的分类名（ParseErrorKind 还原），文本分类（ClassifyError）只作兜底。
    // None=无错误；CalendarMissing=同步日历不存在/被删（界面给"重新连接并建日历"，
    // 绝不静默重建）；BotMissing=应用未添加「机器人」能力（日历 API 应用身份必需，
    // 界面提示在开发者后台添加能力后重试）。
    internal enum FeishuErrorKind
    {
        None, Network, Credential, Permission, CalendarMissing, BotMissing, Other
    }

    // U1：飞书弹窗/设置页共用的界面状态。由 FeishuSync.DeriveState 从当前设置推导，
    // 界面按它整卡切换（标题/副标题/按钮组），不再像旧向导那样"永远显示建站教程"
    internal enum FeishuUiState
    {
        Unconfigured,   // 尚未配置凭据和日历 ID
        ConnectFailed,  // 凭据或日历 ID 缺失，显示错误与重试入口
        Paused,         // 配置齐全但自动同步被用户暂停
        Error,          // 配置齐全、开启中，但最近一轮同步失败（按 Kind 给修复入口）
        Syncing         // 配置齐全、开启中、无未处理故障
    }

    // Connect/Repair/SyncNow 的统一返回。界面按 Kind 提供处理建议。
    internal sealed class FeishuOutcome
    {
        public bool Ok;
        public bool Changed;
        public FeishuErrorKind Kind;
        public string Message;
        public string GuardApproval;
    }

    // 同步引擎：日历事件值对账 + 轮询。由 _bgTimer（15s）触发 MaybePoll 节流，
    // 实际网络操作在 ThreadPool；完成后切回 UI 线程刷新日程/弹气泡
    internal static class FeishuSync
    {
        // 事件映射状态（eventId → 规范形行，空串表示不可管理占位）。
        public static readonly string CalStatePath = Path.Combine(AgendaStore.DataDir, "feishu-calendar-state.txt");

        private static readonly Stopwatch PollInterval = new Stopwatch();
        private static volatile bool _busy;
        internal static bool InProgress { get { return _busy; } }
        private static int _pushPending;
        private static readonly Stopwatch NoticeInterval = new Stopwatch();
        private static string _lastErrText = "";

        // F2/F3：最近一轮 fatal 的错误分类，与 Settings.FeishuLastError 同步设置/清空
        //（见 SetFatal/ClearErrorState）。界面直接读它即可，无须重复分类
        internal static FeishuErrorKind LastErrorKind = FeishuErrorKind.None;

        // ClockForm 注入的 UI 钩子（已在 UI 线程调用）：气泡通知 / 日程变更刷新
        internal static Action<string, string> Notify;
        internal static Action ApplyUi;

        // 日程编辑器保存后立即推送（不影响轮询节流）
        public static void PushSoon() { if (Settings.FeishuEnabled) System.Threading.Interlocked.Exchange(ref _pushPending, 1); }

        public static void MaybePoll(ClockForm clock)
        {
            if (!Settings.FeishuEnabled || CalendarSync.WritesPaused) return;
            if (Settings.FeishuAppId.Length == 0 || Settings.FeishuSecretEnc.Length == 0) return;
            if (Settings.FeishuCalId.Length == 0) return;
            if (_busy) return;
            int intervalMin = Settings.FeishuPollMinutes;
            if (intervalMin < 1) intervalMin = 10;
            bool due = System.Threading.Interlocked.Exchange(ref _pushPending, 0) != 0
                || !PollInterval.IsRunning || PollInterval.Elapsed.TotalMinutes >= intervalMin;
            if (!due) return;
            _busy = true;
            PollInterval.Restart();
            if (!System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool changed = false, fatal = false;
                try
                {
                    string msg = SyncOnce(out changed, out fatal, true);
                    if (msg == null || CalendarSync.WritesPaused || !Settings.FeishuEnabled) return;
                    clock.BeginInvoke((MethodInvoker)delegate
                    {
                        if (clock.IsDisposed || CalendarSync.WritesPaused || !Settings.FeishuEnabled) return;
                        if (changed && ApplyUi != null) { try { ApplyUi(); } catch { } }
                        if (Notify != null)
                        {
                            // F6：fatal 优先于 changed——远端拉到了变更、随后本地上传失败时
                            //（changed=true && fatal=true），旧逻辑会以成功标题「飞书同步」
                            // 弹出且绕过 30 分钟节流（日志里 1248 条带成功标题的失败消息
                            // 的来源）。现在只要 fatal 就按失败标题走节流，无论 changed
                            if (PreferFailureNotify(changed, fatal))
                            {
                                string summary = StoredError(msg, Settings.FeishuLastErrorKind);
                                if (summary != _lastErrText || NoticeInterval.Elapsed.TotalMinutes > 30)
                                {
                                    _lastErrText = summary;
                                    NoticeInterval.Restart();
                                    Notify("飞书同步失败", summary);
                                }
                            }
                            else if (changed) Notify("飞书同步", msg);
                        }
                    });
                }
                catch (InvalidOperationException) { } // Form closed before the UI dispatch.
                finally { _busy = false; }
            })) _busy = false;
        }

        // F6：通知形态判定（纯函数，--selftest 覆盖）——fatal 一律按失败通知处理，
        // 无论该轮是否伴随内容变更
        internal static bool PreferFailureNotify(bool changed, bool fatal)
        {
            return fatal;
        }

        // ---------- F2：错误状态持久化（fatal 出口统一收口，杜绝漏路径） ----------

        // fatal 返回统一经此收口：写 Settings.FeishuLastError / FeishuLastErrorAt /
        // LastErrorKind 并立即落盘。错误分类默认按消息文本 + 最近 HTTP 状态/业务码推断
        private static string SetFatal(out bool fatal, string msg)
        {
            return SetFatal(out fatal, msg, ClassifyError(msg, FeishuApi.LastStatus, FeishuApi.LastBizCode));
        }

        // 显式指定分类的重载：用于不经网络的本地失败（快照/文件锁/本地 IO 等，
        // 此时 FeishuApi.LastStatus 是上一轮的残留值，自动推断不可靠）。
        // R3a：所有 fatal 路径（两个重载最终都到这里）都把分类名持久化——界面判断
        // "是否提供修复按钮"以 Settings.FeishuLastErrorKind 为准
        private static string SetFatal(out bool fatal, string msg, FeishuErrorKind kind)
        {
            fatal = true;
            RecordError(kind, msg);
            return msg;
        }

        // Only locally authored, bounded single-line summaries enter the INI and backups.
        // Manual operations can still display their specific failure in the open dialog.
        internal static string StoredError(string message, string category)
        {
            if (string.IsNullOrEmpty(message)) return "";
            FeishuErrorKind kind = ParseErrorKind(category);
            if (kind == FeishuErrorKind.None) kind = ClassifyError(message, 0, 0);
            switch (kind)
            {
                case FeishuErrorKind.Permission: return "飞书应用缺少 API 权限。";
                case FeishuErrorKind.Credential: return "飞书应用凭据无效或已过期。";
                case FeishuErrorKind.CalendarMissing: return "同步日历没有找到，请检查云端日历。";
                case FeishuErrorKind.BotMissing: return "飞书应用未启用机器人能力。";
                case FeishuErrorKind.Network: return "网络错误，请检查连接后重试。";
                default:
                    if (message.Contains("已暂停同步") || message.Contains("暂停删除") || message.Contains("暂停远端删除"))
                        return "已暂停同步，请核对本地和飞书日程后重试。";
                    return "飞书同步未完成，请在飞书同步设置中重试并查看详情。";
            }
        }

        // 同步和修复过程中发生的鉴权、权限及日历探测错误统一落盘。
        private static void RecordError(FeishuErrorKind kind, string msg)
        {
            Settings.FeishuLastError = StoredError(msg, kind.ToString());
            Settings.FeishuLastErrorAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            Settings.FeishuLastErrorKind = kind.ToString();
            LastErrorKind = kind;
            Settings.Save();
        }

        // 成功/重连/断开时清空错误状态（含持久化的分类名）。成功路径本就每轮
        // Settings.Save() 写 FeishuLastSync，写盘节奏不变（F2）
        private static void ClearErrorState()
        {
            Settings.FeishuLastError = "";
            Settings.FeishuLastErrorAt = "";
            Settings.FeishuLastErrorKind = "";
            LastErrorKind = FeishuErrorKind.None;
        }

        // 单次完整同步（轮询与"立即同步"共用，须在后台线程调用）。
        // changed=本地或远端内容发生变更；fatal=失败（保留旧快照，下次自动重试）。
        // 返回状态文本（成功时同时写入 Settings.FeishuLastSync）。
        // F2：所有 fatal 返回统一经 SetFatal 持久化错误状态，成功路径清空之
        internal static string SyncOnce(out bool changed, out bool fatal, bool automatic = false)
        {
            lock (CalendarSync.WriteGate)
            {
                changed = fatal = false;
                if (automatic && (!Settings.FeishuEnabled || CalendarSync.WritesPaused)) return null;
                string requiredApproval;
                return SyncOnceInner(out changed, out fatal, null, out requiredApproval);
            }
        }

        private static string SyncOnceInner(out bool changed, out bool fatal, string approval, out string requiredApproval)
        {
            changed = false;
            requiredApproval = null;
            try { return SyncAgenda(ref changed, out fatal, approval); }
            catch (CalendarDeleteGuardException ex)
            {
                requiredApproval = ex.Approval;
                return SetFatal(out fatal, ex.Message, FeishuErrorKind.Other);
            }
            catch (Exception ex)
            {
                return SetFatal(out fatal, "飞书同步未完成，可重试：" + ex.Message, FeishuErrorKind.Other);
            }
        }

        private static string SyncAgenda(ref bool changed, out bool fatal, string approval)
        {
            fatal = false;
            if (CalendarSync.WritesPaused || CalendarSync.UseCalDavWriter)
            {
                fatal = true;
                return CalendarSync.WritesPaused ? CalendarSync.RestorePaused : CalendarSync.CalDavActive;
            }
            string calId = Settings.FeishuCalId;
            if (calId.Length == 0)
                return SetFatal(out fatal, "尚未连接飞书日历，请先在设置中完成连接。", FeishuErrorKind.Other);

            TimeZoneInfo zone = MainClock.Zone;
            DateTime today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone).Date;
            string binding = CalendarSync.FeishuBinding;
            AgendaSyncSnapshot snapshot;
            Dictionary<string, string> edits;
            bool agendaHeld;
            using (AgendaStore.TryAcquireFileLock(out agendaHeld))
            {
                if (!agendaHeld) throw new IOException("日程文件正在使用，请稍后重试。");
                snapshot = AgendaSyncSnapshot.Read();
                if (!snapshot.Exists) throw new IOException("未找到本地日程文件，已暂停同步。");
                edits = AgendaEditEvidence.Read(snapshot, binding);
            }
            string[] raw = snapshot.Lines;
            var local = AgendaStore.CanonicalLines(AgendaStore.FilterLines(raw));
            var revisions = new Dictionary<string, string>(StringComparer.Ordinal);
            var owned = new HashSet<string>(StringComparer.Ordinal);
            Dictionary<string, string> state = ReadCalState(CalStatePath, calId, revisions, owned);

            RemoteSnapshot remote;
            if (!TryReadRemote(calId, state, revisions, owned, zone, today, out remote))
            {
                FeishuErrorKind kind = ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode);
                return SetFatal(out fatal, DecorateLoadError(FeishuApi.LastError, kind), kind);
            }
            CalendarReconciler.CalPlan plan = CalendarReconciler.Reconcile(local, remote.Rows, state, trustedEdits: edits);

            var patchTargets = new Dictionary<string, string>(StringComparer.Ordinal);
            var touched = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < plan.PatchIds.Count; i++)
            {
                string id = plan.PatchIds[i], target = plan.PatchLines[i];
                string body = FeishuCalMap.LineToPatchBody(remote.Events[id], remote.Lines[id], target, zone, today);
                if (body == null)
                {
                    KeepRemoteVersion(plan, remote, id);
                    plan.CreateLines.Add(target);
                }
                else patchTargets.Add(id, target);
            }

            if (plan.DeleteIds.Count > 0 && HasInvalidRows(raw))
                return SetFatal(out fatal, "本地日程存在无法解析的行，已暂停远端删除，请修正后重试。", FeishuErrorKind.Other);

            // Build all payloads first. DST-gap and otherwise unrepresentable rows stay local.
            var createBodies = new Dictionary<string, string>(StringComparer.Ordinal);
            int skipped = 0;
            foreach (string line in plan.CreateLines)
            {
                string body = FeishuCalMap.LineToEventBody(line, zone, today);
                if (body == null) { skipped++; continue; }
                createBodies[line] = body;
            }

            var localSet = new HashSet<string>(local, StringComparer.Ordinal);
            bool hasEligibleLocal = createBodies.Count > 0 || patchTargets.Count > 0
                || state.Values.Any(localSet.Contains) || remote.Lines.Values.Any(localSet.Contains);
            if (CalendarDeleteApproval.Require(snapshot, binding, zone.Id, state, revisions,
                remote.Lines, remote.Revisions, plan, hasEligibleLocal, false, approval))
            {
                RemoteSnapshot second;
                if (!TryReadRemote(calId, state, revisions, owned, zone, today, out second))
                    return SetFatal(out fatal, "远端读取复核失败：" + FeishuApi.LastError);
                if (!EqualRevisions(remote, second))
                    return SetFatal(out fatal, "两次读取日历结果不一致，已保留日程并等待重试。", FeishuErrorKind.Other);
            }

            if (createBodies.Count > 0) snapshot.VerifyCurrent();
            foreach (var entry in createBodies)
            {
                string id = FeishuApi.EventCreate(calId, entry.Value, FeishuApi.IdemKey(calId, entry.Key));
                if (id == null) return SetFatal(out fatal, FeishuApi.LastError);
                if (remote.Lines.ContainsKey(id) || plan.NewState.ContainsKey(id))
                    return SetFatal(out fatal, "飞书返回已有日程 ID，已保留本地日程，等待重新对账。", FeishuErrorKind.Other);
                plan.NewState[id] = entry.Key;
                owned.Add(id);
                touched.Add(id);
                changed = true;
            }
            foreach (var entry in patchTargets)
            {
                string id = entry.Key;
                Dictionary<string, object> fresh;
                if (!FeishuApi.TryGetEvent(calId, id, out fresh)) return SetFatal(out fatal, FeishuApi.LastError);
                if (fresh == null || FeishuCalMap.IsException(fresh) || !FeishuCalMap.SamePatchSource(remote.Events[id], fresh)
                    || FeishuCalMap.EventToLine(fresh, zone, today, state[id]) != remote.Lines[id])
                    return SetFatal(out fatal, "远端日程已变化，已保留本地修改，稍后会重新对账。", FeishuErrorKind.Other);
                string body = FeishuCalMap.LineToPatchBody(fresh, remote.Lines[id], entry.Value, zone, today);
                if (body == null)
                    return SetFatal(out fatal, "远端日程无法无损更新，已保留本地修改，稍后会重新对账。", FeishuErrorKind.Other);
                bool acquired;
                using (AgendaStore.TryAcquireFileLock(out acquired))
                {
                    if (!acquired) throw new IOException("本地日程正在使用，请稍后重试。");
                    using (snapshot.VerifyAndHold())
                        if (!FeishuApi.EventPatch(calId, id, body)) return SetFatal(out fatal, FeishuApi.LastError);
                }
                touched.Add(entry.Key);
                changed = true;
            }
            int deleted = 0, protectedDeletes = 0;
            if (plan.DeleteIds.Count > 0)
            {
                bool acquired;
                using (IDisposable guard = AgendaStore.TryAcquireFileLock(out acquired))
                {
                    if (!acquired) throw new IOException("本地日程正在使用，请稍后重试。");
                    using (snapshot.VerifyAndHold())
                    foreach (string id in plan.DeleteIds)
                    {
                        // Feishu has no conditional DELETE. Re-read this event and its
                        // attendees immediately before the request, after all other writes.
                        bool noInvitees;
                        if (!FeishuApi.TryCheckNoInvitees(calId, id, out noInvitees)) return SetFatal(out fatal, FeishuApi.LastError);
                        Dictionary<string, object> fresh;
                        if (!FeishuApi.TryGetEvent(calId, id, out fresh)) return SetFatal(out fatal, FeishuApi.LastError);
                        if (fresh == null || FeishuCalMap.IsCancelled(fresh)) continue;
                        if (!noInvitees || !FeishuCalMap.CanDelete(fresh))
                        {
                            KeepRemoteVersion(plan, remote, id);
                            protectedDeletes++;
                            continue;
                        }
                        if (!FeishuCalMap.SameDeleteTarget(remote.Events[id], fresh))
                            return SetFatal(out fatal, "远端日程或附加信息已变化，已暂停删除并等待重新对账。", FeishuErrorKind.Other);
                        if (!FeishuApi.EventDelete(calId, id)) return SetFatal(out fatal, FeishuApi.LastError);
                        deleted++;
                        changed = true;
                    }
                }
            }

            if (touched.Count > 0 || plan.DeleteIds.Count > 0)
            {
                RemoteSnapshot verified;
                if (!TryReadRemote(calId, plan.NewState, revisions, owned, zone, today, out verified))
                    return SetFatal(out fatal, "远端写入后复核失败：" + FeishuApi.LastError);
                if (!MatchesPlan(plan, remote, verified, touched))
                    return SetFatal(out fatal, "飞书回读与预期不一致，已保留本地日程，稍后会重新对账。", FeishuErrorKind.Other);
                remote = verified;
            }

            // Reuse the raw snapshot transaction so comments and malformed/unrelated
            // rows survive import, deletion and the user's concurrent file edits.
            var starts = remote.Starts.Where(row =>
            {
                string expected;
                return plan.NewState.TryGetValue(row.Key, out expected) && expected == row.Value.Key;
            }).Select(row => row.Value);
            bool applied = false, saved = false;
            try
            {
                AgendaStore.ApplySyncChanges(snapshot, plan.RemoveLocal, plan.AddLocal, agenda =>
                {
                    saved = WriteCalState(CalStatePath, plan.NewState, calId, remote.Revisions, owned);
                    return saved && binding.Length != 0
                        && AgendaReminderTimes.Publish(agenda, AgendaReminderSource.Feishu(binding), zone.Id, starts);
                }, out applied);
            }
            finally { changed = changed || applied; }
            if (!saved)
                return SetFatal(out fatal, "同步已应用，但映射状态写入失败，稍后会重新对账。", FeishuErrorKind.Other);

            Settings.FeishuLastSync = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            ClearErrorState();
            Settings.Save();
            int managed = 0;
            foreach (var entry in plan.NewState) if (entry.Value.Length > 0) managed++;
            string message = "已同步，飞书日历 " + managed + " 条日程（本地 " + local.Count + "）";
            if (plan.Imported > 0) message += " · 拉取 " + plan.Imported;
            if (createBodies.Count > 0) message += " · 上传 " + createBodies.Count;
            if (patchTargets.Count > 0) message += " · 更新 " + patchTargets.Count;
            if (deleted > 0) message += " · 删除 " + deleted;
            if (protectedDeletes > 0) message += " · " + protectedDeletes + " 条远端日程因参与人或附加信息而保留";
            if (skipped > 0) message += " · " + skipped + " 条日程无法无损上传，已保留在本地";
            if (remote.LegacySpans > 0) message += " · " + remote.LegacySpans + " 条旧版跨天日程保留本地日期，请核对飞书时段";
            return message;
        }

        private sealed class RemoteSnapshot
        {
            public readonly List<CalendarReconciler.RemoteEvent> Rows = new List<CalendarReconciler.RemoteEvent>();
            public readonly Dictionary<string, string> Lines = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> Revisions = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, Dictionary<string, object>> Events = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            public readonly Dictionary<string, KeyValuePair<string, DateTime>> Starts =
                new Dictionary<string, KeyValuePair<string, DateTime>>(StringComparer.Ordinal);
            public int LegacySpans;
        }

        private static bool TryReadRemote(string calId, Dictionary<string, string> state, Dictionary<string, string> revisions,
            HashSet<string> owned, TimeZoneInfo zone, DateTime today, out RemoteSnapshot snapshot)
        {
            snapshot = new RemoteSnapshot();
            var ids = new List<string>();
            var events = new List<Dictionary<string, object>>();
            if (!FeishuApi.EventsList(calId, ids, events)) return false;
            var listed = new HashSet<string>(ids, StringComparer.Ordinal);
            for (int i = 0; i < ids.Count; i++)
            {
                if (FeishuCalMap.HasOwnershipMarker(events[i], calId)) owned.Add(ids[i]);
                AddRemote(snapshot, ids[i], events[i], true, state, revisions, owned, calId, zone, today);
            }
            foreach (var entry in state)
            {
                if (entry.Value.Length == 0 || listed.Contains(entry.Key)) continue;
                Dictionary<string, object> found;
                if (!FeishuApi.TryGetEvent(calId, entry.Key, out found)) return false;
                if (found != null) AddRemote(snapshot, entry.Key, found, false, state, revisions, owned, calId, zone, today);
            }
            return true;
        }

        private static void AddRemote(RemoteSnapshot snapshot, string id, Dictionary<string, object> ev, bool listed,
            Dictionary<string, string> state, Dictionary<string, string> revisions, HashSet<string> owned, string calId, TimeZoneInfo zone, DateTime today)
        {
            if (FeishuCalMap.IsCancelled(ev)) return;
            string prior, lastRevision;
            state.TryGetValue(id, out prior);
            revisions.TryGetValue(id, out lastRevision);
            string line = FeishuCalMap.EventToLine(ev, zone, today, prior);
            bool readable = line != null && listed;
            string revision = FeishuCalMap.Revision(ev);
            if (FeishuCalMap.LikelyLegacyShortSpan(ev, prior, line))
            {
                line = prior;
                readable = false;
                snapshot.LegacySpans++;
            }
            else if (!string.IsNullOrEmpty(line))
            {
                DateTime? start = FeishuCalMap.AbsoluteStart(ev);
                if (start.HasValue) snapshot.Starts.Add(id, new KeyValuePair<string, DateTime>(line, start.Value));
            }
            line = line ?? prior ?? "";
            snapshot.Lines.Add(id, line);
            snapshot.Revisions.Add(id, revision);
            snapshot.Events.Add(id, ev);
            snapshot.Rows.Add(new CalendarReconciler.RemoteEvent {
                Id = id, Line = line,
                RevisionChanged = lastRevision != null && lastRevision != revision,
                PreventUpdate = !readable || lastRevision == null || FeishuCalMap.IsException(ev),
                PreventDelete = !readable || (!owned.Contains(id) && Json.Str(ev, "organizer_calendar_id") != calId)
                    || lastRevision != revision || !FeishuCalMap.CanDelete(ev)
            });
        }

        private static bool EqualRevisions(RemoteSnapshot first, RemoteSnapshot second)
        {
            if (first.Revisions.Count != second.Revisions.Count) return false;
            foreach (var entry in first.Revisions)
            {
                string revision;
                if (!second.Revisions.TryGetValue(entry.Key, out revision) || revision != entry.Value) return false;
            }
            return true;
        }

        private static bool MatchesPlan(CalendarReconciler.CalPlan plan, RemoteSnapshot first, RemoteSnapshot second, HashSet<string> touched)
        {
            if (plan.NewState.Count != second.Lines.Count) return false;
            foreach (var entry in plan.NewState)
            {
                string line;
                if (!second.Lines.TryGetValue(entry.Key, out line)) return false;
                if (line != entry.Value && line != CalendarReconciler.WithoutMarker(entry.Value)) return false;
                if (!touched.Contains(entry.Key) && first.Revisions[entry.Key] != second.Revisions[entry.Key]) return false;
            }
            return true;
        }

        private static void KeepRemoteVersion(CalendarReconciler.CalPlan plan, RemoteSnapshot remote, string id)
        {
            string original = remote.Lines[id];
            plan.NewState[id] = original;
            if (!plan.AddLocal.Contains(original)) plan.AddLocal.Add(original);
        }

        private static bool HasInvalidRows(IEnumerable<string> raw)
        {
            foreach (string row in raw)
            {
                string text = row.Trim();
                if (text.Length > 0 && !text.StartsWith("#", StringComparison.Ordinal) && AgendaStore.ParseLine(text) == null)
                    return true;
            }
            return false;
        }

        // ---------- F4：连接 / 修复 / 立即同步 / 断开（统一返回 FeishuOutcome） ----------

        private static FeishuOutcome OutcomeFail(FeishuErrorKind kind, string msg)
        {
            FeishuOutcome oc = new FeishuOutcome();
            oc.Ok = false;
            oc.Changed = false;
            oc.Kind = kind;
            oc.Message = msg;
            return oc;
        }

        private static FeishuOutcome OutcomeOk(bool changed, string msg)
        {
            FeishuOutcome oc = new FeishuOutcome();
            oc.Ok = true;
            oc.Changed = changed;
            oc.Kind = FeishuErrorKind.None;
            oc.Message = msg;
            return oc;
        }

        // 向导"连接"（F4/R1/R4/R6 重做日历版）：候选凭据先行鉴权（a，鉴权失败按真实
        // 原因分类）→ 已有日历探活复用（b，仅日历真被删才重建）→ 手机号换 open_id
        // 并授权 ACL（writer，手机端可编辑）→ 重建全程用局部变量、就绪后一次性落盘（c）
        // → 首次全量对账。无用户交互。allowCreate=false 时日历不存在直接失败、绝不建。
        // 任何一步失败都不改动 Feishu* 设置——不再出现"错 Secret 覆盖正确凭据"
        public static FeishuOutcome Connect(string appId, string secret, string mobile, bool allowCreate)
        {
            lock (CalendarSync.WriteGate)
            {
                if (CalendarSync.WritesPaused || CalendarSync.UseCalDavWriter) return WriterUnavailable();
                try { return ConnectInner(appId, secret, mobile, allowCreate); }
                catch (Exception ex) { return OutcomeFail(FeishuErrorKind.Other, "飞书连接未完成，可重试：" + ex.Message); }
            }
        }

        private static FeishuOutcome WriterUnavailable()
        {
            return OutcomeFail(FeishuErrorKind.Other, CalendarSync.WritesPaused ? CalendarSync.RestorePaused : CalendarSync.CalDavActive);
        }

        private static FeishuOutcome ConnectInner(string appId, string secret, string mobile, bool allowCreate)
        {
            if (appId == null || appId.Trim().Length == 0) return OutcomeFail(FeishuErrorKind.Other, "App ID 不能为空");
            bool hasNewSecret = secret != null && secret.Length > 0;
            if (!hasNewSecret && Settings.FeishuSecretEnc.Length == 0) return OutcomeFail(FeishuErrorKind.Other, "App Secret 不能为空");
            string appIdNorm = appId.Trim();
            // Secret 留空 = 沿用已保存凭据（解密失败让用户重填，不改任何设置）
            string secretPlain = hasNewSecret ? secret : Settings.FeishuSecret;
            if (secretPlain == null || secretPlain.Length == 0)
                return OutcomeFail(FeishuErrorKind.Credential, "已保存的凭据解密失败，请重新填写 App Secret");

            // F4a/R6：鉴权用候选 App ID/Secret、不经 Settings；失败时任何设置都不动。
            // Kind 按真实原因分类——网络超时归 Network 而非 Credential（界面不再误报
            // "凭据无效"），只有拿不准（Other/None）才按凭据问题报
            string token = FeishuApi.GetTokenWith(appIdNorm, secretPlain);
            if (token == null)
            {
                FeishuErrorKind authKind = ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode);
                if (authKind == FeishuErrorKind.None || authKind == FeishuErrorKind.Other) authKind = FeishuErrorKind.Credential;
                return OutcomeFail(authKind, FeishuApi.LastError + "\n请检查 App ID / App Secret，以及应用是否已启用");
            }

            // R4：从这里起缓存里已是候选应用的 token。提交前任何一步失败都要失效缓存
            //（Settings 可能仍是旧凭据，错位会让后台轮询拿错 token 最长挂 2 小时）；
            // 提交成功后缓存与新凭据一致，无需失效
            bool committed = false;
            try
            {
                string enc = DpCred.Protect(secretPlain);
                if (enc.Length == 0) return OutcomeFail(FeishuErrorKind.Other, "凭据加密失败（DPAPI 不可用）");

                // F4c：日历/授权配置先进局部变量，全部就绪后才一次性写入 Settings
                string calId = Settings.FeishuCalId;

                // F4b：已配置过日历 → 探活复用。仅日历真被删（CalendarMissing）才重建；
                // Network/Permission/Other 保持配置原样、设置零改动直接失败——网络抖动
                // 不再触发重建出重复日历
                if (calId.Length > 0 && !FeishuApi.CalProbe(calId, token))
                {
                    FeishuErrorKind probeKind = ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode);
                    if (probeKind != FeishuErrorKind.CalendarMissing)
                        return OutcomeFail(probeKind, "确认同步日历失败：" + FeishuApi.LastError);
                    calId = ""; // 日历真被删了 → 重建
                }
                if (calId.Length == 0)
                {
                    if (!allowCreate)
                        return OutcomeFail(FeishuErrorKind.CalendarMissing, "同步日历不存在（可能已被删除）。请在飞书找回日历或断开后重新连接");
                    calId = FeishuApi.CalCreate(Brand.DisplayName + " · 日程", token);
                    if (calId == null)
                        return OutcomeFail(ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode), FeishuApi.LastError);
                }

                // 授权：手机号换 open_id（已有缓存且本次未填手机号 → 复用），然后加为
                // 日历成员（writer=编辑者，手机端可直接增删改日程，双向同步的根基）
                string openId = Settings.FeishuOpenId;
                string mobileNorm = mobile != null ? mobile.Trim() : "";
                if (mobileNorm.Length > 0 || openId.Length == 0)
                {
                    if (mobileNorm.Length == 0)
                        return OutcomeFail(FeishuErrorKind.Other, "请填写你的飞书手机号（用于把共享日历授权给你，数据只进你自己的租户）");
                    openId = FeishuApi.UserIdByMobile(mobileNorm, token);
                    if (openId == null)
                        return OutcomeFail(ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode), FeishuApi.LastError);
                }
                if (!FeishuApi.CalAclAdd(calId, openId, token))
                    return OutcomeFail(ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode), FeishuApi.LastError);

                // F4a/F4c：到这里鉴权、日历、授权全部就绪 → 一次性提交凭据与日历配置
                if (!TrySaveConnection(true, appIdNorm, enc, calId, openId))
                    return OutcomeFail(FeishuErrorKind.Other, "无法保存飞书连接，请检查 settings.ini 后重试。");
                committed = true; // R4：提交成功，缓存与新凭据一致

                bool changed, fatal;
                string msg = SyncOnce(out changed, out fatal);
                if (fatal) return OutcomeFail(LastErrorKind, "已连接，但首次同步失败：" + msg);
                return OutcomeOk(changed, "已连接并完成首次同步：" + msg +
                    "\n请在飞书客户端「日历」里订阅「" + Brand.DisplayName + " · 日程」，手机上即可查看与编辑");
            }
            finally
            {
                // R4：提交前的任何失败路径（探活/建日历/授权失败…）都失效共享 token
                // 缓存，杜绝"旧凭据配置 + 候选应用 token"错位
                if (!committed) FeishuApi.InvalidateToken();
            }
        }

        // F4d：修复路径（供界面"修复"入口调用）：鉴权 → 重新授权日历（ACL 可能被
        // 用户在飞书端移除，best-effort 补回）→ 立即同步。绝不建新日历——日历不存在
        // 返回 Kind=CalendarMissing，界面据此引导重新连接
        // V4：Repair 的失败出口——已连接（日历配置仍在）时把失败落到持久化错误状态，
        // 让状态卡/设置页与反馈行说同一件事；未连接时不碰（没有可纠正的卡片）。
        // SyncNow 之后的失败已由 SyncOnce 的 SetFatal 记录，不再经此重复落盘
        private static FeishuOutcome RepairFail(FeishuErrorKind kind, string msg)
        {
            if (Settings.FeishuCalId.Length > 0) RecordError(kind, msg);
            return OutcomeFail(kind, msg);
        }

        public static FeishuOutcome Repair()
        {
            lock (CalendarSync.WriteGate)
            {
                if (CalendarSync.WritesPaused || CalendarSync.UseCalDavWriter) return WriterUnavailable();
                try { return RepairInner(); }
                catch (Exception ex) { return RepairFail(FeishuErrorKind.Other, "飞书修复未完成，可重试：" + ex.Message); }
            }
        }

        private static FeishuOutcome RepairInner()
        {
            if (Settings.FeishuAppId.Length == 0 || Settings.FeishuSecretEnc.Length == 0)
                return RepairFail(FeishuErrorKind.Credential, "尚未保存飞书凭据，请先在设置中完成连接");
            if (Settings.FeishuCalId.Length == 0)
                return RepairFail(FeishuErrorKind.CalendarMissing, "未配置同步日历，请断开后重新连接");
            string token = FeishuApi.GetToken(false);
            if (token == null)
            {
                // R6：鉴权失败按真实原因分类（网络超时≠凭据无效），拿不准才归 Credential
                FeishuErrorKind authKind = ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode);
                if (authKind == FeishuErrorKind.None || authKind == FeishuErrorKind.Other) authKind = FeishuErrorKind.Credential;
                return RepairFail(authKind, FeishuApi.LastError);
            }
            if (Settings.FeishuOpenId.Length > 0)
                FeishuApi.CalAclAdd(Settings.FeishuCalId, Settings.FeishuOpenId); // best-effort：失败不阻断
            FeishuOutcome sync = SyncNow();
            if (!sync.Ok) return OutcomeFail(sync.Kind, "已重新授权，但同步仍失败：" + sync.Message);
            return OutcomeOk(sync.Changed, "修复完成：" + sync.Message);
        }

        // F4e：界面"立即同步"入口——与 SyncOnce 同一实现，改为返回 FeishuOutcome，
        // 省去界面自行拼 (changed, fatal) 状态。须在后台线程调用
        public static FeishuOutcome SyncNow(string approval = null)
        {
            lock (CalendarSync.WriteGate)
            {
                if (CalendarSync.WritesPaused || CalendarSync.UseCalDavWriter) return WriterUnavailable();
                bool changed, fatal;
                string requiredApproval;
                string msg = SyncOnceInner(out changed, out fatal, approval, out requiredApproval);
                if (fatal)
                {
                    FeishuOutcome failure = OutcomeFail(LastErrorKind, msg);
                    failure.GuardApproval = requiredApproval;
                    return failure;
                }
                return OutcomeOk(changed, msg);
            }
        }

        // 断开清除凭据、日历 ID、错误及映射，保留用户 open_id、本地日程和云端日历。
        // 再次连接时如无日历 ID 且允许创建，会新建日历。
        public static FeishuOutcome Disconnect()
        {
            lock (CalendarSync.WriteGate)
            {
                if (!TrySaveConnection(false, "", "", "", Settings.FeishuOpenId))
                    return OutcomeFail(FeishuErrorKind.Other, "无法保存断开设置，请检查 settings.ini 后重试。");
                FeishuApi.InvalidateToken();
                bool cleaned = DeleteCalState();
                _lastErrText = "";
                return OutcomeOk(false, cleaned ? "已断开。云端日历仍保留，随时可重新连接。"
                    : "已断开。旧映射文件正在使用，请关闭占用程序后清理。");
            }
        }

        private static bool TrySaveConnection(bool enabled, string appId, string secret, string calendar, string openId)
        {
            lock (CalendarSync.SelectionGate)
            {
                bool oldEnabled = Settings.FeishuEnabled;
                string oldApp = Settings.FeishuAppId, oldSecret = Settings.FeishuSecretEnc;
                string oldCal = Settings.FeishuCalId, oldUser = Settings.FeishuOpenId, oldSync = Settings.FeishuLastSync;
                string oldError = Settings.FeishuLastError, oldErrorAt = Settings.FeishuLastErrorAt, oldKind = Settings.FeishuLastErrorKind;
                FeishuErrorKind oldRuntimeKind = LastErrorKind;

                Settings.FeishuEnabled = enabled;
                Settings.FeishuAppId = appId;
                Settings.FeishuSecretEnc = secret;
                Settings.FeishuCalId = calendar;
                Settings.FeishuOpenId = openId;
                if (!enabled) Settings.FeishuLastSync = "";
                ClearErrorState();
                if (Settings.TrySave()) return true;

                Settings.FeishuEnabled = oldEnabled;
                Settings.FeishuAppId = oldApp;
                Settings.FeishuSecretEnc = oldSecret;
                Settings.FeishuCalId = oldCal;
                Settings.FeishuOpenId = oldUser;
                Settings.FeishuLastSync = oldSync;
                Settings.FeishuLastError = oldError;
                Settings.FeishuLastErrorAt = oldErrorAt;
                Settings.FeishuLastErrorKind = oldKind;
                LastErrorKind = oldRuntimeKind;
                return false;
            }
        }

        // ---------- U1/U2/U3：界面状态推导与文案（纯函数，--selftest 覆盖，无网络无副作用） ----------

        // U1：五态推导。规则（与任务书一致，顺序即优先级）：
        //   凭据 = FeishuAppId 与 FeishuSecretEnc 均非空；日历 = FeishuCalId 非空
        //   两者皆无 → Unconfigured；恰缺其一 → ConnectFailed（上次连接没走完）；
        //   齐全且未启用 → Paused（暂停优先于 Error：用户主动暂停时不该拿旧故障吓人）；
        //   齐全、启用且有持久化错误 → Error；齐全、启用 → Syncing
        internal static FeishuUiState DeriveState(bool hasCredentials, bool hasCalendar, bool enabled, string lastError)
        {
            if (!hasCredentials && !hasCalendar) return FeishuUiState.Unconfigured;
            if (!hasCredentials || !hasCalendar) return FeishuUiState.ConnectFailed;
            if (!enabled) return FeishuUiState.Paused;
            if (!string.IsNullOrEmpty(lastError)) return FeishuUiState.Error;
            return FeishuUiState.Syncing;
        }

        // U1：Error 态当前错误的分类。优先持久化的分类名（重启进程后仍可靠，R3a）；
        // 旧数据只有文本时按文本兜底分类（0 状态 0 业务码，ClassifyError 的纯文本路径）；
        // 仍拿不准 → Other（界面给"重试+修复并重试"组合）。注意：无错误时调用它得到
        // Other 是约定——界面只在 Error 态（FeishuLastError 非空）调用
        internal static FeishuErrorKind CurrentErrorKind()
        {
            FeishuErrorKind k = ParseErrorKind(Settings.FeishuLastErrorKind);
            if (k == FeishuErrorKind.None && !string.IsNullOrEmpty(Settings.FeishuLastError))
                k = ClassifyError(Settings.FeishuLastError, 0, 0);
            if (k == FeishuErrorKind.None) k = FeishuErrorKind.Other;
            return k;
        }

        // U2：设置页「飞书同步」行与弹窗共用的单行状态摘要。lastSync 为 yyyy-MM-dd HH:mm；
        // now 由调用方传入（纯函数——自测用固定 now，不依赖运行日）；Error 态把错误压成
        // 单行限 48 字防撑破行高
        internal static string StatusSummary(FeishuUiState state, string lastSync, int pollMinutes, string lastError, DateTime now)
        {
            switch (state)
            {
                case FeishuUiState.Unconfigured:
                    return "未配置 · 日程可同步到飞书日历（手机可看可改）";
                case FeishuUiState.ConnectFailed:
                    return "连接未完成 · 点击查看";
                case FeishuUiState.Paused:
                {
                    string s = "已连接 · 自动同步已暂停";
                    string t = ShortTime(lastSync, now);
                    if (t.Length > 0) s += " · 上次 " + t;
                    return s;
                }
                case FeishuUiState.Error:
                    return "同步失败：" + OneLineLimit(lastError, 48);
                default: // Syncing
                {
                    if (pollMinutes < 1) pollMinutes = 10; // 与 MaybePoll/新默认同规则：异常值回落 10 分钟（免费版额度友好）
                    string t = ShortTime(lastSync, now);
                    return "已连接 · 每 " + pollMinutes + " 分钟自动同步 · " + (t.Length > 0 ? "上次 " + t : "尚未同步");
                }
            }
        }

        // U3：Error 态按 Kind 的提示文案与按钮组合（纯函数，界面与 --selftest 共用）。
        //   offerRepair        → 界面出现 [修复并重试]（FeishuSync.Repair：重新授权 + 同步，不建日历）
        //   offerRecreate      → 界面出现 [重新连接并建日历]（需确认；仅日历真被删时）
        //   focusCredentials   → 界面出现 [更换凭据]（展开凭据区并聚焦 Secret）
        // BotMissing 特例：不提供修复——机器人能力只能在开发者后台手动添加，加完自动恢复
        internal static string ErrorHint(FeishuErrorKind kind, out bool offerRepair, out bool offerRecreate, out bool focusCredentials)
        {
            offerRepair = false;
            offerRecreate = false;
            focusCredentials = false;
            switch (kind)
            {
                case FeishuErrorKind.BotMissing:
                    return "应用未添加「机器人」能力：开发者后台 → 添加应用能力 → 机器人，添加后点「重试」";
                case FeishuErrorKind.Permission:
                    offerRepair = true; // 权限补不回来，修复会如实报错；重试按钮给"权限已开通"后的快速验证
                    return "应用缺少 API 权限：开发者后台 → 权限管理 → 开通 " + FeishuApi.ScopeCalendar + " 与 " + FeishuApi.ScopeContactId + " 后重试";
                case FeishuErrorKind.Credential:
                    focusCredentials = true;
                    return "凭据无效或已失效，请更换凭据";
                case FeishuErrorKind.CalendarMissing:
                    offerRecreate = true;
                    return "同步日历可能已被删除。重新连接会新建一个日历并上传本地日程";
                case FeishuErrorKind.Network:
                    return "网络不可用，恢复后会自动重试";
                default: // Other/None：拿不准 → 重试 + 修复并重试都给（修复失败也会如实回报）
                    offerRepair = true;
                    return "";
            }
        }

        // U2/U3：错误摘要压成单行（换行折空格、超限截断补省略号）——设置页/弹窗反馈行共用
        internal static string OneLineLimit(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t = s.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
            return t.Length <= max ? t : t.Substring(0, max) + "…";
        }

        // V3：从 yyyy-MM-dd HH:mm 里取简短时刻——与 now 同一天给 HH:mm（当天内"上次 19:04"
        // 简洁且无歧义）；跨天给 MM-dd HH:mm（暂停三天仍显示"上次 19:04"会误导成刚刚）。
        // 解析不出返回空串（不猜格式）。now 由调用方传入，纯函数、自测可用固定值
        internal static string ShortTime(string lastSync, DateTime now)
        {
            if (string.IsNullOrEmpty(lastSync)) return "";
            int i = lastSync.IndexOf(' ');
            if (i < 0 || i + 1 >= lastSync.Length) return "";
            string t = lastSync.Substring(i + 1).Trim();
            if (t.Length != 5 || t[2] != ':') return "";
            DateTime day;
            if (!DateTime.TryParseExact(lastSync.Substring(0, i).Trim(), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out day)) return "";
            return day.Date == now.Date ? t : day.ToString("MM-dd", CultureInfo.InvariantCulture) + " " + t;
        }

        // ---------- F1/F3/F5：判定纯函数（--selftest 覆盖，无网络无副作用） ----------

        // F3/R2/R3b：错误分类。httpStatus/bizCode 为 0 时忽略（R3b：不再有"0 状态+0
        // 业务码 → Network"的兜底——持久化的本地错误文本如"agenda.txt 正被占用"
        // 会被误归 Network；未知文本一律 Other）。分类要宽容：拿不准一律 Other。
        // 信号约定（v1.5 日历方向）：
        //   [190007]/bot_id/机器人 → BotMissing（日历 API 应用身份要求已添加机器人能力）
        //   鉴权失败 / app_id / app_secret / tenant_access_token / 凭据、HTTP 401 → Credential
        //   permission / scope / 权限、HTTP 403 → Permission
        //   HTTP 404、"NotFound"/"not found"、[191000]/[191001]/[191003]
        //     （日历不存在/无效/已删/类型不符）→ CalendarMissing
        //     （R2：不再认"日历可能被删除"——那是本程序追加的装饰文案，必须先按原文
        //     分类、仅 CalendarMissing 才追加，否则超时会被这句带偏成"日历已被删除"）
        //   超时/WebException 常见英文文案、中文 .NET 网络异常（基础连接已经关闭/
        //     无法解析/远程名称/连接已关闭/请求被中止/发送时发生错误）、网络错误 → Network
        // 注：飞书业务码官方清单未联网核实，190007/191000 族之外不做精确映射，依赖响应 msg 文本。
        // 顺序即优先级：机器人/凭据类信号先于 NotFound（"app id not found" 是鉴权问题
        // 不是缺日历），权限先于日历（权限错误不能误归缺日历）
        internal static FeishuErrorKind ClassifyError(string msg, int httpStatus, int bizCode)
        {
            string s = msg == null ? "" : msg.Trim();
            string low = s.ToLowerInvariant();
            if (low.Length == 0 && httpStatus == 0 && bizCode == 0) return FeishuErrorKind.None;
            if (bizCode == 190007 || low.Contains("190007") || low.Contains("bot_id")
                || low.Contains("机器人"))
                return FeishuErrorKind.BotMissing;
            if (low.Contains("鉴权失败") || low.Contains("app_id") || low.Contains("app id")
                || low.Contains("app_secret") || low.Contains("app secret")
                || low.Contains("tenant_access_token") || low.Contains("凭据")
                || httpStatus == 401)
                return FeishuErrorKind.Credential;
            if (httpStatus == 403 || low.Contains("permission") || low.Contains("scope") || low.Contains("权限"))
                return FeishuErrorKind.Permission;
            if (httpStatus == 404 || bizCode == 191000 || bizCode == 191001 || bizCode == 191003
                || low.Contains("notfound") || low.Contains("not found")
                || low.Contains("191000") || low.Contains("191001") || low.Contains("191003")
                || low.Contains("日历没有找到") || low.Contains("日历已经被删除") || low.Contains("invalid calendar"))
                return FeishuErrorKind.CalendarMissing;
            if (low.Contains("超时") || low.Contains("timeout") || low.Contains("timed out")
                || low.Contains("网络错误") || low.Contains("网络异常") || low.Contains("无法连接")
                // R3b：中文 .NET/HttpWebRequest 网络异常文案（zh-CN 运行时下 WebException 消息）
                || low.Contains("基础连接已经关闭") || low.Contains("连接已关闭")
                || low.Contains("无法解析") || low.Contains("远程名称")
                || low.Contains("请求被中止") || low.Contains("发送时发生错误")
                || low.Contains("unable to connect") || low.Contains("remote server")
                || low.Contains("connection") || low.Contains("could not be resolved")
                || low.Contains("no such host") || low.Contains("getresponse") || low.Contains("socket"))
                return FeishuErrorKind.Network;
            return FeishuErrorKind.Other;
        }

        // R2：加载失败文案装饰（纯函数）——仅日历缺失类错误追加"日历可能被删除"引导。
        // 此前任何失败都拼这句，分类器又把它当缺失信号，一次超时就会被
        // 误报成"日历已被删除"并诱导用户重建出重复日历
        internal static string DecorateLoadError(string lastError, FeishuErrorKind kind)
        {
            string s = lastError == null ? "" : lastError;
            return kind == FeishuErrorKind.CalendarMissing
                ? s + "（同步日历可能被删除，可在飞书同步设置中重新连接）"
                : s;
        }

        // R3a/U0：持久化的分类名 → 枚举（纯函数）。空/未知一律 None——旧版本 settings.ini
        // 没有该 key 读出来是空串。U0：不再用 Enum.TryParse——它会把数字串（"5"/"99"）
        // 解析成对应数值的枚举值，用户手改 settings.ini 或旧数据出错时会伪装成合法分类，
        // 进而错误地决定"是否提供修复按钮"；这里只接受枚举名（忽略大小写、Trim）
        internal static FeishuErrorKind ParseErrorKind(string s)
        {
            if (string.IsNullOrEmpty(s)) return FeishuErrorKind.None;
            string name = s.Trim();
            foreach (string n in Enum.GetNames(typeof(FeishuErrorKind)))
                if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
                    return (FeishuErrorKind)Enum.Parse(typeof(FeishuErrorKind), n);
            return FeishuErrorKind.None;
        }

        // ---------- 事件映射状态（C3：feishu-calendar-state.txt） ----------

        private const string CalStateMark = "# ChinaClock 飞书日历同步状态（勿手改）";

        // Keep the legacy cal= header and id<TAB>line records. Older builds ignore
        // the revision headers ahead of the delimiter and can still read this file.
        public static bool SaveCalStateTo(string path, Dictionary<string, string> state, string calId)
        {
            return WriteCalState(path, state, calId, new Dictionary<string, string>(), new HashSet<string>());
        }

        private static bool WriteCalState(string path, Dictionary<string, string> state, string calId,
            Dictionary<string, string> revisions, HashSet<string> owned)
        {
            try
            {
                var lines = new List<string> { CalStateMark, "cal=" + calId };
                var order = new List<string>(state.Keys);
                order.Sort(StringComparer.Ordinal);
                foreach (string id in order)
                {
                    string revision;
                    if (revisions.TryGetValue(id, out revision))
                        lines.Add("rev=" + id + "\t" + revision + "\t" + (owned.Contains(id) ? "1" : "0"));
                }
                lines.Add("---");
                foreach (string id in order) lines.Add(id + "\t" + state[id]);
                CalendarSyncState.WriteAtomic(path, lines);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public static Dictionary<string, string> LoadCalStateFrom(string path, string calId)
        {
            return ReadCalState(path, calId, new Dictionary<string, string>(), new HashSet<string>());
        }

        private static Dictionary<string, string> ReadCalState(string path, string calId,
            Dictionary<string, string> revisions, HashSet<string> owned)
        {
            var entries = new Dictionary<string, string>(StringComparer.Ordinal);
            string[] raw;
            try { raw = File.ReadAllLines(path); }
            catch (FileNotFoundException) { return entries; }
            catch (DirectoryNotFoundException) { return entries; }
            if (raw.Length < 3 || !raw[0].StartsWith(CalStateMark, StringComparison.Ordinal) || !raw[1].StartsWith("cal=", StringComparison.Ordinal))
                throw InvalidCalState();
            if (raw[1].Substring(4).Trim() != calId) return entries;
            int delimiter = Array.IndexOf(raw, "---");
            if (delimiter < 2) throw InvalidCalState();
            for (int i = delimiter + 1; i < raw.Length; i++)
            {
                if (raw[i].Length == 0) continue;
                int tab = raw[i].IndexOf('\t');
                if (tab <= 0) throw InvalidCalState();
                string id = raw[i].Substring(0, tab).Trim();
                string line = raw[i].Substring(tab + 1).Trim();
                if (id.Length == 0 || entries.ContainsKey(id) || (line.Length > 0 && AgendaStore.ParseLine(line) == null))
                    throw InvalidCalState();
                entries.Add(id, line.Length == 0 ? "" : AgendaStore.CanonicalLine(line));
            }
            for (int i = 2; i < delimiter; i++)
            {
                string row = raw[i];
                if (!row.StartsWith("rev=", StringComparison.Ordinal)) continue;
                string[] parts = row.Substring(4).Split('\t');
                if (parts.Length != 3 || !entries.ContainsKey(parts[0]) || parts[1].Length != 64
                    || (parts[2] != "0" && parts[2] != "1") || revisions.ContainsKey(parts[0])) throw InvalidCalState();
                revisions.Add(parts[0], parts[1]);
                if (parts[2] == "1") owned.Add(parts[0]);
            }
            return entries;
        }

        private static InvalidDataException InvalidCalState()
        {
            return new InvalidDataException("飞书映射状态无法读取，已暂停本轮同步，请备份并检查状态文件。");
        }

        public static bool DeleteCalState()
        {
            try { File.Delete(CalStatePath); return true; }
            catch (DirectoryNotFoundException) { return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
