using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace ChinaClock
{
    // F3/R3a：同步错误分类。持久化两份：文本（Settings.FeishuLastError）与分类名
    //（Settings.FeishuLastErrorKind，枚举名字符串）——界面判断"是否提供修复按钮"
    // 优先读持久化的分类名（ParseErrorKind 还原），文本分类（ClassifyError）只作兜底。
    // None=无错误；CalendarMissing=同步日历不存在/被删（界面给"重新连接并建日历"，
    // 绝不静默重建）；BotMissing=应用未添加「机器人」能力（日历 API 应用身份必需，
    // 界面只给"重试"，去后台加机器人后自愈）。v1.5 起旧 bitable 的
    // TableMissing/FieldMissing/ColumnMissing 三类随表格方向一并移除
    internal enum FeishuErrorKind
    {
        None, Network, Credential, Permission, CalendarMissing, BotMissing, Other
    }

    // U1：飞书弹窗/设置页共用的界面状态。由 FeishuSync.DeriveState 从当前设置推导，
    // 界面按它整卡切换（标题/副标题/按钮组），不再像旧向导那样"永远显示建站教程"
    internal enum FeishuUiState
    {
        Unconfigured,   // 凭据与表格全无：显示教程+凭据输入
        ConnectFailed,  // 凭据与表格恰缺其一：上次连接没走完，显示错误与重试
        Paused,         // 配置齐全但自动同步被用户暂停
        Error,          // 配置齐全、开启中，但最近一轮同步失败（按 Kind 给修复入口）
        Syncing         // 配置齐全、开启中、无未处理故障
    }

    // F4e：Connect/Repair/SyncNow 的统一返回。下一阶段界面重做按 Kind 分类提示
    //（如 TableMissing → 引导重新连接）、按 Message 原文展示
    internal sealed class FeishuOutcome
    {
        public bool Ok;
        public bool Changed;
        public FeishuErrorKind Kind;
        public string Message;
    }

    // 同步引擎：日历事件值对账 + 轮询。由 _bgTimer（15s）触发 MaybePoll 节流，
    // 实际网络操作在 ThreadPool；完成后切回 UI 线程刷新日程/弹气泡
    internal static class FeishuSync
    {
        // C3：事件映射状态（eventId → 规范形行；""=不可管理占位）。值对账天然幂等：
        // 状态丢失只退化为"重新采纳"（⑦），不会产生重复事件或误删——因此不需要
        // 旧表格方向的三方合并快照与 pending 机制
        public static readonly string CalStatePath = Path.Combine(AgendaStore.DataDir, "feishu-calendar-state.txt");

        private static DateTime _lastPoll = DateTime.MinValue;
        private static bool _busy;
        private static DateTime _pushDue = DateTime.MinValue;   // 编辑后尽快推送
        private static DateTime _lastErrNotify = DateTime.MinValue; // 同一错误 30 分钟内只弹一次
        private static string _lastErrText = "";

        // F2/F3：最近一轮 fatal 的错误分类，与 Settings.FeishuLastError 同步设置/清空
        //（见 SetFatal/ClearErrorState）。界面直接读它即可，无须重复分类
        internal static FeishuErrorKind LastErrorKind = FeishuErrorKind.None;

        // ClockForm 注入的 UI 钩子（已在 UI 线程调用）：气泡通知 / 日程变更刷新
        internal static Action<string, string> Notify;
        internal static Action ApplyUi;

        // 日程编辑器保存后立即推送（不影响轮询节流）
        public static void PushSoon() { if (Settings.FeishuEnabled) _pushDue = DateTime.Now; }

        public static void MaybePoll(ClockForm clock)
        {
            if (!Settings.FeishuEnabled) return;
            if (Settings.FeishuAppId.Length == 0 || Settings.FeishuSecretEnc.Length == 0) return;
            if (Settings.FeishuCalId.Length == 0) return;
            if (_busy) return;
            int intervalMin = Settings.FeishuPollMinutes;
            if (intervalMin < 1) intervalMin = 2;
            bool due = _pushDue != DateTime.MinValue || (DateTime.Now - _lastPoll).TotalMinutes >= intervalMin;
            if (!due) return;
            _busy = true;
            _lastPoll = DateTime.Now;
            _pushDue = DateTime.MinValue;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool changed = false, fatal = false;
                string msg = SyncOnce(out changed, out fatal);
                try
                {
                    clock.BeginInvoke((MethodInvoker)delegate
                    {
                        if (changed && ApplyUi != null) { try { ApplyUi(); } catch { } }
                        if (Notify != null)
                        {
                            // F6：fatal 优先于 changed——远端拉到了变更、随后本地上传失败时
                            //（changed=true && fatal=true），旧逻辑会以成功标题「飞书同步」
                            // 弹出且绕过 30 分钟节流（日志里 1248 条带成功标题的失败消息
                            // 的来源）。现在只要 fatal 就按失败标题走节流，无论 changed
                            if (PreferFailureNotify(changed, fatal))
                            {
                                if (msg != _lastErrText || (DateTime.Now - _lastErrNotify).TotalMinutes > 30)
                                {
                                    _lastErrText = msg;
                                    _lastErrNotify = DateTime.Now;
                                    Notify("飞书同步失败", msg);
                                }
                            }
                            else if (changed) Notify("飞书同步", msg);
                        }
                    });
                }
                catch { }
                _busy = false;
            });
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

        // V4：失败状态落盘的内核（SetFatal 复用）。Repair 在同步之前就失败（鉴权/探测/
        // 补列）时也经此记录——否则弹窗反馈行显示新错误、状态卡仍按旧的 FeishuLastError
        // 给提示，最长要等下一轮轮询才纠正
        private static void RecordError(FeishuErrorKind kind, string msg)
        {
            Settings.FeishuLastError = msg ?? "";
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
        public static string SyncOnce(out bool changed, out bool fatal)
        {
            lock (CalendarSync.WriteGate) { return SyncOnceInner(out changed, out fatal); }
        }

        private static string SyncOnceInner(out bool changed, out bool fatal)
        {
            changed = false;
            fatal = false;
            if (CalendarSync.UseCalDavWriter)
            {
                fatal = true;
                return CalendarSync.CalDavActive;
            }
            if (Settings.FeishuCalId.Length == 0)
            {
                // F2：配置缺失也是 fatal，落持久化错误状态（分类显式 Other——此时没有
                // 任何网络调用，LastStatus 是残留值，文本自动推断不可靠）
                return SetFatal(out fatal, "尚未连接飞书日历，请先在 设置 → 飞书同步 中完成连接", FeishuErrorKind.Other);
            }
            string token = FeishuApi.GetToken(false);
            if (token == null) return SetFatal(out fatal, FeishuApi.LastError);

            TimeZoneInfo zone = MainClock.Zone;
            DateTime today = MainClock.Now.Date;

            // 1) 拉远端全量事件（固定大窗口 + 分页，规避"无窗口不分页截断"被误判为删除）
            var rIds = new List<string>();
            var rEvs = new List<Dictionary<string, object>>();
            if (!FeishuApi.EventsList(Settings.FeishuCalId, rIds, rEvs))
            {
                // R2 同款策略：先按原始错误（未装饰的 LastError + HTTP 状态/业务码）分类，
                // 仅 CalendarMissing 才追加"日历可能被删除"提示——超时/权限等失败保持原文
                FeishuErrorKind loadKind = ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode);
                return SetFatal(out fatal, DecorateLoadError(FeishuApi.LastError, loadKind), loadKind);
            }

            // 2) 反推规范形行（cancelled/无标题 → 当作不存在；复杂重复 → 空串占位）
            var remote = new List<CalendarReconciler.RemoteEvent>();
            for (int i = 0; i < rIds.Count; i++)
            {
                string line = FeishuCalMap.EventToLine(rEvs[i], zone);
                if (line == null) continue;
                remote.Add(new CalendarReconciler.RemoteEvent { Id = rIds[i], Line = line });
            }

            // 3) 映射状态（日历对不上 → 作废重来，进入 ⑦ 采纳模式，防误删）
            Dictionary<string, string> state = LoadCalState(Settings.FeishuCalId);

            // 4) 本地提交事务（审查 S02 同款）：远端请求在锁外，"读本地 → 对账 → 落盘"
            // 在同一临界区内完成。临界区只含本地文件操作与纯函数，不含网络请求
            CalendarReconciler.CalPlan plan;
            int localTotal;
            {
                bool acquired;
                using (IDisposable lk = AgendaStore.TryAcquireFileLock(out acquired))
                {
                    if (!acquired)
                    {
                        return SetFatal(out fatal, "agenda.txt 正被其他写入方占用，本轮同步已跳过（稍后自动重试）。", FeishuErrorKind.Other);
                    }
                    List<string> localRaw;
                    if (!AgendaStore.TryValidLines(out localRaw))
                    {
                        return SetFatal(out fatal, "读取本地日程失败，本轮同步已跳过：" + (AgendaStore.LoadError ?? "IO 错误"), FeishuErrorKind.Other);
                    }
                    List<string> local = AgendaStore.CanonicalLines(localRaw);
                    plan = CalendarReconciler.Reconcile(local, remote, state);
                    if (plan.GuardTripped)
                    {
                        // ⑩ 误删守卫：疑似事件列表被截断/日历被清空 → 复核一次远端读取。
                        // 两次一致 = 真删除（用户在手机上清理了日程），放行执行；不一致 =
                        // 列表异常，本轮拒绝。手机端批量清理只会多花一次读取，不会被卡死
                        var cIds = new List<string>();
                        var cEvs = new List<Dictionary<string, object>>();
                        if (!FeishuApi.EventsList(Settings.FeishuCalId, cIds, cEvs))
                        {
                            FeishuErrorKind ck = ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode);
                            return SetFatal(out fatal, "远端读取复核失败：" + FeishuApi.LastError, ck);
                        }
                        var second = new Dictionary<string, string>();
                        for (int ci = 0; ci < cIds.Count; ci++)
                        {
                            string cl = FeishuCalMap.EventToLine(cEvs[ci], zone);
                            if (cl == null) continue;
                            second[cIds[ci]] = cl;
                        }
                        var first = new Dictionary<string, string>();
                        foreach (CalendarReconciler.RemoteEvent rr in remote) first[rr.Id] = rr.Line;
                        bool sameFetch = first.Count == second.Count;
                        if (sameFetch)
                            foreach (KeyValuePair<string, string> kv in first)
                            {
                                string sv2;
                                if (!second.TryGetValue(kv.Key, out sv2) || sv2 != kv.Value) { sameFetch = false; break; }
                            }
                        if (!sameFetch)
                            return SetFatal(out fatal, "两次读取日历结果不一致（疑似事件列表被截断或日历正在被修改），已拒绝本轮同步以防误删；稍后会自动重试。如确要清空日历，请在设置中断开后重新连接", FeishuErrorKind.Other);
                        // 复核一致：按真实删除放行
                    }
                    localTotal = local.Count;
                    if (plan.RemoveLocal.Count > 0 || plan.AddLocal.Count > 0)
                    {
                        var removed = new HashSet<string>(plan.RemoveLocal);
                        var final = new List<string>();
                        var seenFinal = new HashSet<string>();
                        foreach (string s in local) if (!removed.Contains(s) && seenFinal.Add(s)) final.Add(s);
                        foreach (string s in plan.AddLocal) if (seenFinal.Add(s)) final.Add(s);
                        if (!AgendaStore.ReplaceAll(final))
                        {
                            return SetFatal(out fatal, "写入本地日程失败，本轮同步已跳过：" + (AgendaStore.LoadError ?? "IO 错误"), FeishuErrorKind.Other);
                        }
                        changed = true;
                    }
                }
            }

            // 5) 远端操作：新建（幂等键防重）→ 更新 → 删除。任何失败 → fatal（映射状态
            // 不落，下轮以实际远端重新对账收敛；幂等键保证重试不产生重复事件）
            foreach (string line in plan.CreateLines)
            {
                string body = FeishuCalMap.LineToEventBody(line, zone, today);
                if (body == null) continue; // 农历/不可表达行对账层已剔除，防御性跳过
                string newId = FeishuApi.EventCreate(Settings.FeishuCalId, body, FeishuApi.IdemKey(Settings.FeishuCalId, line));
                if (newId == null) return SetFatal(out fatal, FeishuApi.LastError);
                plan.NewState[newId] = line;
                changed = true;
            }
            for (int i = 0; i < plan.PatchIds.Count; i++)
            {
                string body = FeishuCalMap.LineToEventBody(plan.PatchLines[i], zone, today);
                if (body == null) continue;
                if (!FeishuApi.EventPatch(Settings.FeishuCalId, plan.PatchIds[i], body))
                    return SetFatal(out fatal, FeishuApi.LastError);
                changed = true;
            }
            foreach (string did in plan.DeleteIds)
            {
                if (!FeishuApi.EventDelete(Settings.FeishuCalId, did))
                    return SetFatal(out fatal, FeishuApi.LastError);
                changed = true;
            }

            // 6) 映射状态落盘（C3：写失败不是灾难——下轮经 ⑦ 采纳重新对账，不产生重复事件）
            if (!SaveCalState(plan.NewState, Settings.FeishuCalId))
            {
                return SetFatal(out fatal, "同步已应用，但映射状态写入失败——下轮同步将自动重新对账（值对账幂等，不会产生重复事件）。", FeishuErrorKind.Other);
            }

            Settings.FeishuLastSync = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            ClearErrorState(); // F2：成功即清空 FeishuLastError/At 与 LastErrorKind（Save 在下一行，写盘节奏不变）
            Settings.Save();
            int managed = 0;
            foreach (KeyValuePair<string, string> kv in plan.NewState) if (kv.Value.Length > 0) managed++;
            string head = "已是最新，飞书日历 " + managed + " 条日程（本地 " + localTotal + "）";
            if (plan.Imported > 0 || plan.Uploaded > 0 || plan.DeletedCount > 0 || plan.PatchIds.Count > 0)
            {
                head = "已同步，飞书日历 " + managed + " 条日程";
                if (plan.Imported > 0) head += " · 拉取 " + plan.Imported;
                if (plan.Uploaded > 0) head += " · 上传 " + plan.Uploaded;
                if (plan.PatchIds.Count > 0) head += " · 更新 " + plan.PatchIds.Count;
                if (plan.DeletedCount > 0) head += " · 删除 " + plan.DeletedCount;
            }
            return head;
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
                if (CalendarSync.UseCalDavWriter) return WriterUnavailable();
                return ConnectInner(appId, secret, mobile, allowCreate);
            }
        }

        private static FeishuOutcome WriterUnavailable()
        {
            return new FeishuOutcome { Message = CalendarSync.CalDavActive, Kind = FeishuErrorKind.Other };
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
                if (calId.Length > 0 && !FeishuApi.CalProbe(calId))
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
                    calId = FeishuApi.CalCreate(Brand.DisplayName + " · 日程");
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
                    openId = FeishuApi.UserIdByMobile(mobileNorm);
                    if (openId == null)
                        return OutcomeFail(ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode), FeishuApi.LastError);
                }
                if (!FeishuApi.CalAclAdd(calId, openId))
                    return OutcomeFail(ClassifyError(FeishuApi.LastError, FeishuApi.LastStatus, FeishuApi.LastBizCode), FeishuApi.LastError);

                // F4a/F4c：到这里鉴权、日历、授权全部就绪 → 一次性提交凭据与日历配置
                Settings.FeishuAppId = appIdNorm;
                Settings.FeishuSecretEnc = enc;
                Settings.FeishuCalId = calId;
                Settings.FeishuOpenId = openId;
                Settings.FeishuEnabled = true;
                ClearErrorState(); // F2：重连成功即清掉历史故障（随本次 Save 落盘）
                Settings.Save();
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
                if (CalendarSync.UseCalDavWriter) return WriterUnavailable();
                return RepairInner();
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
        public static FeishuOutcome SyncNow()
        {
            lock (CalendarSync.WriteGate)
            {
                if (CalendarSync.UseCalDavWriter) return WriterUnavailable();
                bool changed, fatal;
                string msg = SyncOnceInner(out changed, out fatal);
                if (fatal) return OutcomeFail(LastErrorKind, msg);
                return OutcomeOk(changed, msg);
            }
        }

        // F4f：断开并清除全部飞书痕迹（凭据/日历配置/错误状态/映射状态）。
        // 本地日程文件与云端日历都不动；FeishuOpenId 保留（非敏感，重连时免填手机号，
        // 重新填入凭据即可复用原日历）
        public static void Disconnect()
        {
            Settings.FeishuEnabled = false;
            Settings.FeishuAppId = "";
            Settings.FeishuSecretEnc = "";
            Settings.FeishuCalId = "";
            Settings.FeishuLastSync = "";
            ClearErrorState(); // F2：断开即清空 FeishuLastError/At
            Settings.Save();
            DeleteCalState(); // 映射状态作废——重连后值对账会重新采纳，不产生重复事件
            _lastErrText = "";
            _lastErrNotify = DateTime.MinValue;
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

        // 原子写（审查 S03 同款）：临时文件 + File.Replace，读者永远看到完整状态。
        // 返回 false=写失败（必须可见——引擎据此报 fatal；值对账幂等，下轮经 ⑦ 采纳
        // 重新对账即可恢复一致，不会产生重复事件或误删）
        public static bool SaveCalState(Dictionary<string, string> state, string calId)
        {
            return SaveCalStateTo(CalStatePath, state, calId);
        }

        public static Dictionary<string, string> LoadCalState(string calId)
        {
            return LoadCalStateFrom(CalStatePath, calId);
        }

        // 显式路径变体（--selftest 用临时目录，不触碰真实数据目录）
        public static bool SaveCalStateTo(string path, Dictionary<string, string> state, string calId)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                List<string> outp = new List<string>();
                outp.Add(CalStateMark);
                outp.Add("cal=" + (calId ?? ""));
                outp.Add("---");
                foreach (KeyValuePair<string, string> kv in state) outp.Add(kv.Key + "\t" + kv.Value);
                string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllLines(tmp, outp.ToArray());
                try { File.Replace(tmp, path, null); }
                catch (PlatformNotSupportedException) { File.Copy(tmp, path, true); File.Delete(tmp); }
                catch (IOException) { File.Copy(tmp, path, true); File.Delete(tmp); }
                return true;
            }
            catch { return false; }
        }

        // cal≠状态记录的日历 → 作废返回空（换日历只增不删，防误删——与旧快照换表
        // 同款防线）。行统一 CanonicalLine 迁移别名；""=不可管理占位原样保留
        public static Dictionary<string, string> LoadCalStateFrom(string path, string calId)
        {
            var empty = new Dictionary<string, string>();
            try
            {
                if (!File.Exists(path)) return empty;
                string[] raw = File.ReadAllLines(path);
                if (raw.Length == 0 || !raw[0].StartsWith(CalStateMark)) return empty;
                string cal = "";
                bool body = false;
                var dict = new Dictionary<string, string>();
                for (int i = 1; i < raw.Length; i++)
                {
                    // 先按 \t 切分再 Trim 各段——不可管理占位行是 "id\t"（值为空串），
                    // 整行 Trim 会剥掉尾部制表符导致条目被丢弃
                    string t = raw[i].TrimEnd('\r');
                    if (!body)
                    {
                        string th = t.Trim();
                        if (th.StartsWith("cal=")) cal = th.Substring(4);
                        else if (th == "---") body = true;
                        continue;
                    }
                    int tab = t.IndexOf('\t');
                    if (tab <= 0) continue;
                    string id = t.Substring(0, tab).Trim();
                    string line = t.Substring(tab + 1).Trim();
                    if (id.Length == 0) continue;
                    dict[id] = line.Length > 0 ? AgendaStore.CanonicalLine(line) : "";
                }
                if (cal.Length > 0 && cal != calId) return empty;
                return dict;
            }
            catch { return empty; }
        }

        public static void DeleteCalState()
        {
            try { if (File.Exists(CalStatePath)) File.Delete(CalStatePath); } catch { }
        }
    }
}
