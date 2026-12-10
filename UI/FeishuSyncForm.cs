using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ChinaClock
{
    // 飞书同步设置/向导（设置窗「飞书同步…」进入）。三步：建应用 → 填凭据 → 开同步。
    // 操作即时生效（无保存按钮），App Secret 经 DPAPI 加密存入 settings.ini
    // ============================ 飞书同步弹窗（U3 重做） ============================

    // 旧版是静态三步向导：已连接用户打开，看到的仍是整屏建应用教程、空的 Secret 框和
    // "连接并自动建表"主按钮，与没配置时一模一样；打开期间后台同步照常进行但界面不刷新；
    // 出故障时毫无提示（本机日志曾静默失败近 4 天）。
    // 重做（U3/U4）：按 FeishuSync.DeriveState 显示五种状态卡片——
    //   Syncing/Paused/Error：状态标题 + 副标题 + 操作行（立即同步/打开同步表格/自动同步/
    //     轮询间隔）+「更多 ▾」折叠区（更换凭据/断开连接）；Error 按 Kind 给提示与按钮
    //     （FeishuSync.ErrorHint：修复并重试 / 重试 / 更换凭据 / 重新连接并建表）。
    //   Unconfigured/ConnectFailed：凭据输入 + 折叠教程（原第 1 步文案原样沿用）+ 连接按钮。
    // 反馈：底部唯一状态标签，所有按钮的反馈都写到这里；网络操作在线程池执行、
    // BeginInvoke 回 UI；Esc / × 关闭，操作即时生效、无"确定"按钮。
    // U4：打开期间 2s 定时器跟随后台同步刷新；正在输入凭据或网络操作中不重排。
    // 逻辑宽 520，高度随状态/折叠区变化，经 ThemedDialog.ResizeTo 重算圆角与关闭热区。
    internal sealed class FeishuSyncForm : ThemedDialog
    {
        private static readonly int[] PollOptions = { 1, 2, 5, 10, 30 };

        // C4：已保存 Secret 的占位掩码——输入框预填它表示"已有加密凭据"（PasswordChar
        // 下视觉上就是一串圆点，与已保存语义一致），真实值永不回显；提交时归一为空串
        // = 沿用已保存凭据。真实 Secret 为字母数字串，不会与此撞形；用户改 Secret 时
        // 先清空再输入即可
        private const string SavedMask = "●●●●●●●●●●";

        private System.Windows.Forms.Timer _refresh; // U4：2s 跟随后台同步（关闭时 Stop+Dispose，可置 null）
        private FeishuUiState _state;
        private bool _building;   // Rebuild 期间抑制控件事件（勾选/下拉初始化回填会触发事件）
        private bool _busy;       // 网络操作进行中：按钮禁用、刷新不重排
        private bool _more;       // 「更多 ▾」折叠区展开（已连接三态）
        private string _sig = ""; // U4：上次重绘的状态签名（状态五元组任一变化才重排）
        private string _fbText = "";
        private int _fbKind;      // 0=info 1=success 2=error
        private Label _fb;        // 底部唯一反馈标签（Rebuild 里重建，SetFeedback 直接改它）
        private readonly List<Control> _ui = new List<Control>();              // 本轮布局的控件（重排时整体换掉）
        private readonly List<RoundButton> _actions = new List<RoundButton>(); // 网络操作期间要禁用的按钮
        private TextBox _tbAppId, _tbSecret, _tbMobile; // 凭据+手机号输入（凭据区与「更多」区共用同一组字段）

        public FeishuSyncForm()
            : base("飞书同步", 520, 260)
        {
            // C5：接入弹窗不置顶——对照浏览器教程填凭据是主场景，置顶会把浏览器
            // 操作区整个盖住且无法切到后面；点浏览器即沉底，点设置窗（模态 owner）
            // 或 Alt+Tab 随时拉回，Windows 模态标准行为
            TopMost = false;
            Rebuild();
            // U4：打开期间实时跟随后台同步——"上次同步"随轮询推进、后台故障自动把卡片
            // 切成 Error。仅在 (state,LastSync,LastError,Enabled,PollMinutes) 任一变化时重排，
            // 且正在输入凭据 / 网络操作进行中时绝不重排（不得改写文本框或打断点击）
            _refresh = new System.Windows.Forms.Timer();
            _refresh.Interval = 2000;
            _refresh.Tick += delegate { RefreshIfChanged(); };
            _refresh.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_refresh != null) { _refresh.Stop(); _refresh.Dispose(); _refresh = null; }
            base.OnFormClosed(e);
        }

        // V2：--feishu-demo:more 视觉入口——显示时直接展开「更多」折叠区（更换凭据/断开连接）
        internal void OpenMore()
        {
            _more = true;
            Rebuild();
        }

        // ---------- 状态与签名 ----------

        private static bool HasCred() { return Settings.FeishuAppId.Length > 0 && Settings.FeishuSecretEnc.Length > 0; }
        private static bool HasCal() { return Settings.FeishuCalId.Length > 0; }

        // U4：重排条件签名。含折叠区开关（本地状态）与设置五元组（外部变化）
        private string Sig()
        {
            return _state + "|" + _more + "|" + Settings.FeishuLastSync + "|"
                + Settings.FeishuLastError + "|" + Settings.FeishuEnabled + "|" + Settings.FeishuPollMinutes + "|" + CalendarSync.WritesPaused;
        }

        // 用户是否正在编辑凭据/手机号：任一文本框聚焦、App ID 与已保存不一致（改了一半）
        // 或 Secret/手机号已有输入。此时 2s 刷新必须跳过——不得改写文本框或重排布局
        private bool InputsDirty()
        {
            if (_busy) return true;
            if (_tbAppId != null && (_tbAppId.Focused || _tbSecret.Focused || _tbMobile.Focused)) return true;
            if (_tbAppId != null && _tbAppId.Text.Trim() != Settings.FeishuAppId) return true;
            if (_tbSecret != null && _tbSecret.Text.Length > 0 && _tbSecret.Text != SavedMask) return true; // 掩码=已保存占位，不算改动
            if (_tbMobile != null && _tbMobile.Text.Length > 0) return true;
            return false;
        }

        private void RefreshIfChanged()
        {
            if (IsDisposed || Disposing || _busy) return;
            if (InputsDirty()) return;
            if (Sig() == _sig) return; // 无变化不重绘（避免每 2s 闪烁/打断下拉框）
            Rebuild();
        }

        // ---------- 布局 ----------

        // 全量重建：清掉上一轮控件（共享字体归 ThemedDialog 统一释放，控件可安全 Dispose），
        // 按当前状态重新排布并 ResizeTo。反馈文本/折叠状态在字段里，重排后原样恢复
        private void Rebuild()
        {
            _building = true;
            foreach (Control c in _ui) { Controls.Remove(c); c.Dispose(); }
            _ui.Clear();
            _actions.Clear();
            _tbAppId = null;
            _tbSecret = null;
            _tbMobile = null;

            const int W = 520, padL = 22, padR = 22;
            int cw = W - padL - padR;
            bool hasCred = HasCred(), hasCal = HasCal();
            _state = FeishuSync.DeriveState(hasCred, hasCal, Settings.FeishuEnabled && !CalendarSync.WritesPaused, Settings.FeishuLastError);

            int y = _state == FeishuUiState.Unconfigured || _state == FeishuUiState.ConnectFailed
                ? BuildUnconfigured(W, padL, padR, cw, hasCal)
                : BuildConnected(W, padL, padR, cw, hasCred, hasCal);

            // 底部唯一反馈标签（info=Sub / success=Good / error=Red；重排后原样恢复）
            _fb = MakeLabel(_fbText, _fSub, FbColor(), padL, y, cw, 30);
            y += 30;

            ResizeTo(W, y + 16); // U3：运行时改尺寸必须同步重算圆角 Region 与关闭热区
            _building = false;
            _sig = Sig();
        }

        // 未配置 / 连接未完成：状态头部 + 凭据/手机号输入 + 连接主按钮 + 折叠教程。返回反馈行 y
        private int BuildUnconfigured(int W, int padL, int padR, int cw, bool hasCal)
        {
            bool unconf = _state == FeishuUiState.Unconfigured;
            string lastError = Settings.FeishuLastError;
            MakeLabel(unconf ? "○ 尚未连接" : "○ 连接未完成", _fTitle, P.Text, padL, 56, cw, 24);
            // 副标题：一句话用途即可（V5）——隐私说明与展开教程首句重复，保留在教程 TutIntro 里；
            // 连接未完成给错误原文（最多 2 行）或缺日历提示
            string sub = unconf
                ? "让日程与手机飞书日历自动互通（双向）。"
                : (lastError.Length > 0 ? FeishuSync.OneLineLimit(lastError, 44 * 2 - 1) : "凭据已保存，但同步日历尚未建立");
            MakeLabel(sub, _fSub, P.Sub, padL, 84, cw, 34);

            // C4：连接未完成也要有按 Kind 的引导行（与已连接失败态同一 ErrorHint 来源，
            // 不会各说各话）——此前只露错误原文，190007 这类错误用户不知道该去后台
            // 加机器人。引导行省略时 y 不位移
            int y = 130;
            if (!unconf && lastError.Length > 0)
            {
                bool hRep, hRec, hFoc;
                string hint = FeishuSync.ErrorHint(FeishuSync.CurrentErrorKind(), out hRep, out hRec, out hFoc);
                if (hint.Length > 0)
                {
                    MakeLabel(hint, _fSub, P.Sub, padL, 118, cw, 18);
                    y = 152;
                }
            }
            // 连接主按钮先创建（Tab 顺序第一位）：窗体显示时初始焦点自动落在它身上，
            // 文本框不获首焦点就不会自动全选/滚动已保存的 App ID（首行只见光标后的尾部）
            RoundButton btnConn = NewBtn(unconf ? "连接并开始同步" : "重试连接", 140, true);
            btnConn.TabStop = true; // RoundButton 默认 TabStop=false；这里要当初始焦点（文本框不获首焦点就不会自动全选/滚动）
            btnConn.Click += delegate
            {
                string appId = _tbAppId != null ? _tbAppId.Text.Trim() : "";
                string secret = _tbSecret != null ? _tbSecret.Text : "";
                if (secret == SavedMask) secret = ""; // 掩码占位 = 沿用已保存凭据
                string mobile = _tbMobile != null ? _tbMobile.Text.Trim() : "";
                string err = ConnectGuardError(appId, secret, mobile);
                if (err.Length > 0) { SetFeedback(err, 2); return; }
                // allowCreate = !hasCal：缺日历才允许自动建（日历还在时不重建）
                RunAsync("正在连接（鉴权 → 建日历 → 授权 → 首次同步）",
                    delegate { return FeishuSync.Connect(appId, secret, mobile, !hasCal); });
            };
            _ui.Add(btnConn);
            Controls.Add(btnConn);
            _actions.Add(btnConn);

            y = AddCredRow(padL, cw, y); // App ID + App Secret + 手机号 三行输入

            // 只有存在已保存凭据时"留空沿用"才成立
            if (Settings.FeishuSecretEnc.Length > 0)
            {
                MakeLabel("Secret 留空 = 沿用已保存的凭据（加密存储、不回显）", _fSub, P.Sub, padL + 84, y + 1, cw - 84, 16);
                y += 20;
            }
            y += 6;
            btnConn.Location = new Point(Scale(padL), Scale(y));
            y += 32 + 12;

            // 折叠教程开关（Unconfigured 默认展开 / ConnectFailed 默认收起，构造器已按状态定）
            AddBtn("如何获取 App ID / Secret（约 2 分钟）", 300, false, padL, y, delegate
            {
                // C5：教程改为独立弹窗（非模态）——此前展开教程会把主卡片撑到很高，
                // 置顶状态下直接盖住浏览器操作区；现在主卡片高度恒定，教程窗可随手
                // 关掉/挪开/沉到浏览器后面，对照着填凭据
                foreach (Form f in Application.OpenForms)
                    if (f is FeishuTutDialog) { f.Activate(); return; } // 已开着 → 带到前面
                new FeishuTutDialog(delegate { return _tbAppId != null ? _tbAppId.Text.Trim() : ""; }).Show(this);
            });
            y += 32 + 4;
            return y;
        }

        // 已连接三态（Syncing/Paused/Error）：状态头部 + 操作行 + 选项行 +「更多」折叠区
        private int BuildConnected(int W, int padL, int padR, int cw, bool hasCred, bool hasCal)
        {
            string lastSync = Settings.FeishuLastSync, lastError = Settings.FeishuLastError;
            string title, sub = "";
            Color titleC;
            if (_state == FeishuUiState.Syncing)
            {
                title = "● 已连接 · 自动同步中";
                titleC = P.Good;
                sub = "App ID " + Settings.FeishuAppId + " · " + (lastSync.Length > 0 ? "上次同步 " + lastSync : "尚未同步");
            }
            else if (_state == FeishuUiState.Paused)
            {
                // V1：字形用 ‖（U+2016，msyh.ttc cmap 存在）。⏸ U+23F8 不在雅黑 cmap 里，
                // GDI 链接字体不可靠时会渲染成方块（tofu）
                title = "‖ 已连接 · 自动同步已暂停";
                titleC = P.Sub;
                sub = CalendarSync.WritesPaused ? CalendarSync.RestorePaused : (lastSync.Length > 0 ? "上次同步 " + lastSync : "尚未同步");
            }
            else
            {
                title = "▲ 同步失败 · 上次成功 " + (lastSync.Length > 0 ? lastSync : "从未");
                titleC = P.Red; // 错误原文单独占一个 3 行区，见下
            }
            MakeLabel(title, _fTitle, titleC, padL, 56, cw, 24);
            int y = 84;

            FeishuErrorKind ekind = FeishuErrorKind.None;
            bool rep = false, rec = false, foc = false;
            if (_state == FeishuUiState.Error)
            {
                // 副标题 = 错误原文（换行折成空格，最多 3 行、超出省略）+ 一行按 Kind 的提示
                MakeLabel(FeishuSync.OneLineLimit(lastError, 44 * 3 - 1), _fSub, P.Sub, padL, y, cw, 48);
                y += 52;
                ekind = FeishuSync.CurrentErrorKind(); // 分类与提示/按钮同源，不会各说各话
                string hint = FeishuSync.ErrorHint(ekind, out rep, out rec, out foc);
                if (hint.Length > 0)
                {
                    MakeLabel(hint, _fSub, P.Sub, padL, y, cw, 18);
                    y += 22;
                }
            }
            else
            {
                MakeLabel(sub, _fSub, P.Sub, padL, y, cw, 18);
                y += 22;
                if (_state == FeishuUiState.Paused && lastError.Length > 0)
                {
                    // 暂停 ≠ 故障消失：持久化的失败摘要仍要可见（红色单行）
                    MakeLabel("上次失败：" + FeishuSync.OneLineLimit(lastError, 48), _fSub, P.Red, padL, y, cw, 18);
                    y += 22;
                }
            }

            // ---- 操作行 1：状态相关主按钮（[打开同步表格] 有链接才显示）----
            y += 10;
            int x = padL;
            if (_state == FeishuUiState.Syncing)
            {
                x = AddBtn("立即同步", 88, true, x, y, RunSyncNow);
            }
            else if (_state == FeishuUiState.Paused)
            {
                // Paused 主按钮 = 开启自动同步（纯本地开关，即时生效）；[立即同步] 保留为次按钮
                x = AddBtn("开启自动同步", 112, true, x, y, delegate { SetAutomatic(true); });
                x = AddBtn("立即同步", 88, false, x, y, RunSyncNow);
            }
            else
            {
                // Error：按钮组完全由 ErrorHint 的三个开关推导（与提示文案同源，不会各说各话）
                if (foc)
                    x = AddBtn("更换凭据", 104, true, x, y, delegate
                    {
                        _more = true; // 展开凭据区并聚焦 Secret
                        BeginInvoke((MethodInvoker)delegate
                        {
                            if (IsDisposed) return;
                            Rebuild();
                            if (_tbSecret != null) _tbSecret.Focus();
                        });
                    });
                if (rec)
                    x = AddBtn("重新连接并建日历", 148, true, x, y, delegate
                    {
                        // 建日历是重操作且会全量上传，必须显式确认；确认后走 Connect 的
                        // "新日历就绪才落盘"流程（F4c），中途失败不破坏现有配置
                        string msg = "重新连接会在飞书新建一个同步日历，并把本地日程全部上传。\n原日历不会被删除。继续吗？";
                        if (MessageBox.Show(msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                        RunAsync("正在重新连接并建日历",
                            delegate { return FeishuSync.Connect(Settings.FeishuAppId, "", null, true); });
                    });
                if (rep)
                {
                    if (ekind == FeishuErrorKind.Other || ekind == FeishuErrorKind.None)
                    {
                        // 拿不准的错误：先重试（多数自愈），修复作为次选
                        x = AddBtn("重试", 80, true, x, y, RunSyncNow);
                        x = AddBtn("修复并重试", 104, false, x, y, RunRepair);
                    }
                    else
                    {
                        x = AddBtn("修复并重试", 104, true, x, y, RunRepair);
                        x = AddBtn("重试", 80, false, x, y, RunSyncNow);
                    }
                }
                if (!rep && !rec && !foc)
                    x = AddBtn("重试", 80, true, x, y, RunSyncNow); // ColumnMissing / Network：只有重试
            }
            if (Settings.FeishuCalId.Length > 0)
                AddBtn("打开飞书日历", 112, false, x, y, delegate
                {
                    try { Process.Start("https://www.feishu.cn/calendar"); }
                    catch (Exception ex) { SetFeedback("打开失败：" + ex.Message, 2); }
                });
            y += 32 + 10;

            // ---- 操作行 2：选项行（自动同步 / 轮询间隔）+ 右侧「更多」折叠 ----
            CheckBox cb = new CheckBox();
            cb.Text = "自动同步";
            cb.Font = _fText;
            cb.ForeColor = P.Text;
            cb.BackColor = P.Back;
            cb.AutoSize = true;
            cb.Checked = Settings.FeishuEnabled && !CalendarSync.WritesPaused;
            cb.Enabled = hasCred && hasCal; // 未就绪时禁用（连接三态下恒为 true，防御性保留）
            cb.Location = new Point(Scale(padL), Scale(y + 2));
            cb.CheckedChanged += delegate
            {
                if (_building || _busy) return;
                bool enabled = cb.Checked;
                if (enabled && CalendarSync.WritesPaused)
                {
                    _building = true;
                    cb.Checked = false;
                    _building = false;
                }
                SetAutomatic(enabled);
            };
            _ui.Add(cb);
            Controls.Add(cb);

            MakeLabel("轮询间隔", _fText, P.Text, padL + 124, y + 4, 70, 18);
            ComboBox cbo = new ComboBox();
            cbo.DropDownStyle = ComboBoxStyle.DropDownList;
            cbo.Font = _fText;
            cbo.BackColor = P.Dark ? Color.FromArgb(40, 40, 40) : Color.White;
            cbo.ForeColor = P.Text;
            cbo.Size = new Size(Scale(96), Scale(24));
            cbo.Location = new Point(Scale(padL + 196), Scale(y));
            foreach (int m in PollOptions) cbo.Items.Add(m + " 分钟");
            int idx = Array.IndexOf(PollOptions, Settings.FeishuPollMinutes);
            cbo.SelectedIndex = idx >= 0 ? idx : Array.IndexOf(PollOptions, 10); // 异常值回落默认 10 分钟（_building=true，事件被抑制）
            cbo.SelectedIndexChanged += delegate
            {
                if (_building) return;
                if (cbo.SelectedIndex < 0) return;
                Settings.FeishuPollMinutes = PollOptions[cbo.SelectedIndex];
                Settings.Save();
                SetFeedback("轮询间隔已改为 " + PollOptions[cbo.SelectedIndex] + " 分钟", 0);
            };
            _ui.Add(cbo);
            Controls.Add(cbo);

            AddBtn(_more ? "更多 ▴" : "更多 ▾", 76, false, W - padR - 76, y, delegate
            {
                _more = !_more;
                BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) Rebuild(); });
            });
            y += 26 + 10;

            // ---- 「更多」折叠区：更换凭据 + 断开连接 ----
            if (_more)
            {
                y += 2;
                MakeLabel("更换凭据", _fText, P.Text, padL, y, cw, 18);
                y += 24;
                y = AddCredRow(padL, cw, y);
                MakeLabel("App ID 改过则 Secret 必填；留空沿用已保存的凭据", _fSub, P.Sub, padL + 84, y + 1, cw - 84, 16);
                y += 20;
                y += 4;
                bool canReuseCal = hasCal; // 日历还在 → 重连不建；日历没了 → 允许自动建
                AddBtn("保存并重新连接", 132, true, padL, y, delegate
                {
                    string appId = _tbAppId != null ? _tbAppId.Text.Trim() : "";
                    string secret = _tbSecret != null ? _tbSecret.Text : "";
                    if (secret == SavedMask) secret = ""; // 掩码占位 = 沿用已保存凭据
                    string mobile = _tbMobile != null ? _tbMobile.Text.Trim() : "";
                    string err = ConnectGuardError(appId, secret, mobile);
                    if (err.Length > 0) { SetFeedback(err, 2); return; }
                    RunAsync("正在重新连接",
                        delegate { return FeishuSync.Connect(appId, secret, mobile, !canReuseCal); });
                });
                RoundButton btnOff = NewBtn("断开连接", 96, false);
                btnOff.TextC = P.Red; // 中性按钮样式 + 红色文字：危险动作但不抢主按钮的强调色
                btnOff.Location = new Point(Scale(padL + 140), Scale(y));
                AddBtn("接入教程", 96, false, padL + 244, y, delegate
                {
                    foreach (Form f in Application.OpenForms)
                        if (f is FeishuTutDialog) { f.Activate(); return; }
                    new FeishuTutDialog(delegate { return _tbAppId != null ? _tbAppId.Text.Trim() : ""; }).Show(this);
                });
                btnOff.Click += delegate
                {
                    // 断开清的是本机凭据/映射状态，云端日历与本地日程都不动
                    if (MessageBox.Show("断开飞书同步并清除已保存的凭据？\n本地日程文件不受影响；云端日历保留（重新填入凭据可复用）。",
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    RunAsync("正在断开…", delegate
                    {
                        FeishuSync.Disconnect();
                        return new FeishuOutcome { Ok = true, Message = "已断开。云端日历仍保留，随时可重新连接。" };
                    }, false, delegate { _more = false; });
                };
                _ui.Add(btnOff);
                Controls.Add(btnOff);
                _actions.Add(btnOff);
                y += 32 + 12;
            }
            return y;
        }

        // 凭据+手机号输入三行（App ID / App Secret / 飞书手机号）。标签列宽 80 逻辑 px，
        // "App Secret" 已是上限——「更多」区里"留空沿用"的说明放在下方提示行，
        // 不再塞进标签（塞进去会被截成"App"）
        private int AddCredRow(int padL, int cw, int y)
        {
            MakeLabel("App ID", _fText, P.Text, padL, y + 4, 80, 18);
            TextBox tbId = new TextBox();
            tbId.Text = Settings.FeishuAppId;
            _tbAppId = tbId;
            NewTextRow(tbId, cw - 84, 26, padL + 84, y);
            y += 32;
            MakeLabel("App Secret", _fText, P.Text, padL, y + 4, 80, 18);
            TextBox tbSec = new TextBox();
            tbSec.PasswordChar = '●';
            if (Settings.FeishuSecretEnc.Length > 0) tbSec.Text = SavedMask; // 已保存凭据 → 掩码占位（不回显明文）
            _tbSecret = tbSec;
            NewTextRow(tbSec, cw - 84, 26, padL + 84, y);
            y += 32;
            MakeLabel("飞书手机号", _fText, P.Text, padL, y + 4, 80, 18);
            TextBox tbMob = new TextBox();
            _tbMobile = tbMob;
            NewTextRow(tbMob, cw - 84, 26, padL + 84, y);
            y += 32;
            MakeLabel(Settings.FeishuOpenId.Length > 0
                ? "已授权过可留空；换飞书账号才需重填"
                : "用于把共享日历授权给你（数据只进你自己的飞书）",
                _fSub, P.Sub, padL + 84, y + 1, cw - 84, 16);
            return y + 20;
        }

        // ---------- 控件工厂（坐标一律逻辑值，内部 Scale） ----------

        private Label MakeLabel(string text, Font f, Color c, int x, int y, int w, int h)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = f;
            l.ForeColor = c;
            l.BackColor = P.Back;
            l.AutoSize = false;
            l.Size = new Size(Scale(w), Scale(h));
            l.Location = new Point(Scale(x), Scale(y));
            _ui.Add(l);
            Controls.Add(l);
            return l;
        }

        // 文本框外包圆角描边容器（ThemedDialog.NewTextWrap 同款视觉，坐标逻辑值）
        private Control NewTextRow(TextBox tb, int w, int h, int x, int y)
        {
            Panel box = NewTextWrap(tb, Scale(w), Scale(h));
            tb.Width = Scale(w) - Scale(20); // 文本框占满容器内部（TextBox 默认宽 ~100px，长文本会在小框里自己滚动）
            box.Location = new Point(Scale(x), Scale(y));
            _ui.Add(box);
            Controls.Add(box);
            return box;
        }

        private int AddBtn(string text, int w, bool primary, int x, int y, EventHandler onClick)
        {
            RoundButton b = NewBtn(text, w, primary);
            b.Location = new Point(Scale(x), Scale(y));
            b.Click += onClick;
            _ui.Add(b);
            Controls.Add(b);
            _actions.Add(b);
            return x + w + 8;
        }

        private Color FbColor()
        {
            if (_fbKind == 1) return P.Good;
            if (_fbKind == 2) return P.Red;
            return P.Sub;
        }

        private void SetFeedback(string text, int kind)
        {
            _fbText = text ?? "";
            _fbKind = kind;
            if (_fb != null && !_fb.IsDisposed)
            {
                // 直接改文字与颜色，不触发重排（重排会打断用户正在进行的操作）
                _fb.Text = _fbText;
                _fb.ForeColor = FbColor();
            }
        }

        private void EnableActions(bool on)
        {
            foreach (RoundButton b in _actions) b.Enabled = on;
            foreach (Control control in _ui)
                if (control is CheckBox) control.Enabled = on && HasCred() && HasCal();
        }

        // ---------- 动作 ----------

        private void RunSyncNow(object s, EventArgs e)
        {
            RunAsync("正在同步…", delegate { return FeishuSync.SyncNow(); });
        }

        private void RunRepair(object s, EventArgs e)
        {
            RunAsync("正在修复（重新授权日历 + 立即同步，不建新日历）…", delegate { return FeishuSync.Repair(); });
        }

        private void SetAutomatic(bool enabled)
        {
            if (enabled && CalendarSync.WritesPaused)
            {
                RunAsync("正在恢复自动同步…", delegate
                {
                    bool ok = CalendarSync.SetFeishuAutomatic(true);
                    return new FeishuOutcome { Ok = ok, Message = ok ? "已开启自动同步" : CalendarSync.CalDavActive };
                });
                return;
            }
            bool saved = CalendarSync.SetFeishuAutomatic(enabled);
            SetFeedback(saved ? (enabled ? "已开启自动同步" : "已暂停自动同步") : CalendarSync.CalDavActive, saved ? 1 : 2);
            BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) Rebuild(); });
        }

        // 网络操作统一入口：禁用操作按钮 → 线程池执行 → BeginInvoke 回 UI 写反馈。
        // 成功且内容有变化时调用 ApplyUi 刷新面板；随后重排反映最新状态
        private void RunAsync(string doing, Func<FeishuOutcome> work, bool resumeOnRestore = true, Action completed = null)
        {
            if (_busy) return;
            bool resume = resumeOnRestore && CalendarSync.WritesPaused;
            if (resume && CalendarSync.UseCalDavWriter) { SetFeedback(CalendarSync.CalDavActive, 2); return; }
            if (resume && MessageBox.Show(this, CalendarSync.ResumePrompt, Text, MessageBoxButtons.OKCancel,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            _busy = true;
            EnableActions(false);
            SetFeedback(doing, 0);
            if (!System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                FeishuOutcome oc;
                try
                {
                    oc = RunFeishuWork(work, resume);
                }
                catch (Exception ex) { oc = new FeishuOutcome { Message = "飞书操作未完成，可重试：" + ex.Message }; }
                try { BeginInvoke((MethodInvoker)delegate { FinishAsync(oc, completed); }); }
                catch (InvalidOperationException) { } // Window was closed while work was in flight.
            })) FinishAsync(new FeishuOutcome { Message = "无法启动飞书操作，请稍后重试。" }, null);
        }

        private static FeishuOutcome RunFeishuWork(Func<FeishuOutcome> work, bool resume)
        {
            if (!resume) return work();
            lock (CalendarSync.WriteGate)
            {
                if (CalendarSync.UseCalDavWriter) return new FeishuOutcome { Message = CalendarSync.CalDavActive };
                if (!CalendarSync.ResumeAfterRestore()) return new FeishuOutcome { Message = "无法保存恢复同步设置，请稍后重试。" };
                return work();
            }
        }

        private void FinishAsync(FeishuOutcome outcome, Action completed)
        {
            if (IsDisposed || Disposing) return;
            _busy = false;
            EnableActions(true);
            SetFeedback(outcome.Message, outcome.Ok ? 1 : 2);
            if (outcome.Ok)
            {
                if (outcome.Changed && FeishuSync.ApplyUi != null) { try { FeishuSync.ApplyUi(); } catch { } }
                if (_tbSecret != null) _tbSecret.Text = "";
                if (completed != null) { completed(); Rebuild(); return; }
            }
            if (!InputsDirty()) Rebuild();
            else _sig = "";
        }

        // U3：客户端侧的连接前校验。与 Connect 的服务端判定互补：
        //   App ID 为空 / Secret 空且没有任何已保存凭据 → 直接提示；
        //   App ID 与已保存的不同则 Secret 必填（否则会用旧 Secret 配新 App ID，必然鉴权失败）；
        //   从未授权过（FeishuOpenId 空）且手机号空 → 授权无从进行，直接提示
        private string ConnectGuardError(string appId, string secret, string mobile)
        {
            if (secret == SavedMask) secret = ""; // 掩码占位 = 沿用已保存凭据
            if (appId.Length == 0) return "请填写 App ID（开发者后台 → 凭证与基础信息）";
            if (secret.Length == 0 && Settings.FeishuSecretEnc.Length == 0) return "请填写 App Secret";
            if (secret.Length == 0 && Settings.FeishuAppId.Length > 0 && Settings.FeishuAppId != appId)
                return "App ID 与已保存的不一致，请重新填写 App Secret";
            if (mobile.Length == 0 && Settings.FeishuOpenId.Length == 0)
                return "请填写飞书手机号（首次连接用于把共享日历授权给你）";
            return "";
        }
    }

    // ============================ 飞书接入教程弹窗（C5） ============================

    // 接入教程的独立非模态弹窗：此前教程展开区直接长在主卡片里，未连接时整卡被撑到
    // 很高，置顶状态下一屏放不下还会盖住浏览器操作区。拆出来后主卡片高度恒定，
    // 教程窗可挪开/关掉/沉到浏览器后面（同样不置顶），对照着填凭据互不打断。
    // appIdGetter：实时取主卡片 App ID 输入框（"打开应用设置页"按钮需要；非模态
    // 期间用户可能继续输入，取实时值而不是打开时的快照）
    internal sealed class FeishuTutDialog : ThemedDialog
    {
        // 接入教程正文（v1.5 日历版）：机器人能力是日历 API 应用身份的硬要求，
        // 必须放在显眼一步；权限与免发版口径沿用旧教程实测结论。
        // 排版约定：序号后统一一个空格；续行统一 4 个半角空格缩进（≈序号+空格的
        // 起点位置）；Intro 手动断句避免自动折行断在标点前
        private static readonly string TutIntro =
            "日程双向同步到你自己的飞书日历（共享日历），不经过任何第三方服务器。\r\n" +
            "Secret 加密保存在本机，数据只进你自己的租户。";
        private static readonly string TutBody =
            "① 开发者后台 →「创建企业自建应用」（名称随意）\r\n" +
            "    「凭证与基础信息」页可查 App ID / App Secret\r\n" +
            "② 左侧「添加应用能力」→ 添加「机器人」（日历接口必需）\r\n" +
            "③ 左侧「权限管理」→「批量导入/导出权限」\r\n" +
            "    粘贴复制的 JSON → 确认新增权限 → 申请开通（个人租户秒过）\r\n" +
            "④ 无需发布版本。回主弹窗填 App ID / Secret / 手机号 → 连接";

        private readonly Func<string> _appIdGetter;
        private Label _fb; // 底部反馈（复制成功/浏览器打开失败）

        public FeishuTutDialog(Func<string> appIdGetter)
            : base("飞书接入教程", 470, 316)
        {
            _appIdGetter = appIdGetter;
            TopMost = false; // 与主弹窗一致：可沉到浏览器后面，对照教程填凭据
            Build();
        }

        private void Build()
        {
            const int padL = 22, padR = 22, W = 470;
            int cw = W - padL - padR;
            // C7 布局：Intro 两行（Sub 色弱化）→ 段间留白 → 正文 6 行（用正文色
            // _fText 9F 提升可读性，行高 ≈18px）→ 按钮行 → 反馈行
            int y = 56;
            MakeLabel(TutIntro, _fSub, P.Sub, padL, y, cw, 40);
            y += 52;
            MakeLabel(TutBody, _fText, P.Text, padL, y, cw, 112);
            y += 122;
            int x = padL;
            x = AddBtn("打开开发者后台", 128, false, x, y, delegate
            {
                try { Process.Start(FeishuApi.ConsoleUrl); }
                catch (Exception ex) { SetFeedback("打开浏览器失败：" + ex.Message, 2); }
            });
            x = AddBtn("复制权限 JSON", 128, false, x, y, delegate
            {
                try
                {
                    // 与控制台「批量导入/导出权限」对话框的原生格式一致（scopes.tenant 数组）
                    Clipboard.SetText(
                        "{\r\n  \"scopes\": {\r\n    \"tenant\": [\r\n      \"" +
                        FeishuApi.ScopeCalendar + "\",\r\n      \"" + FeishuApi.ScopeContactId +
                        "\"\r\n    ]\r\n  }\r\n}");
                    SetFeedback("已复制权限 JSON → 权限管理 →「批量导入/导出权限」→ 粘贴 →「下一步，确认新增权限」", 1);
                }
                catch (Exception ex) { SetFeedback("复制失败：" + ex.Message, 2); }
            });
            AddBtn("打开应用设置页", 128, false, x, y, delegate
            {
                string id = _appIdGetter != null ? _appIdGetter() : "";
                if (id.Length == 0) { SetFeedback("先在主弹窗填写 App ID，可直达该应用的设置页", 2); return; }
                try { Process.Start("https://open.feishu.cn/app/" + id); }
                catch (Exception ex) { SetFeedback("打开浏览器失败：" + ex.Message, 2); }
            });
            y += 32 + 10;
            _fb = MakeLabel("", _fSub, P.Sub, padL, y, cw, 30);
            y += 30;
            ResizeTo(W, y + 12);
        }

        private int AddBtn(string text, int w, bool primary, int x, int y, EventHandler onClick)
        {
            RoundButton b = NewBtn(text, w, primary);
            b.Location = new Point(Scale(x), Scale(y));
            b.Click += onClick;
            Controls.Add(b);
            return x + w + 8;
        }

        private Label MakeLabel(string text, Font f, Color c, int x, int y, int w, int h)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = f;
            l.ForeColor = c;
            l.BackColor = P.Back;
            l.AutoSize = false;
            l.Size = new Size(Scale(w), Scale(h));
            l.Location = new Point(Scale(x), Scale(y));
            Controls.Add(l);
            return l;
        }

        private void SetFeedback(string text, int kind)
        {
            if (_fb == null || _fb.IsDisposed) return;
            _fb.Text = text ?? "";
            _fb.ForeColor = kind == 1 ? P.Good : (kind == 2 ? P.Red : P.Sub);
        }
    }
}
