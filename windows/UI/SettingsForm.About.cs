using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace ChinaClock
{
    // 「关于与更新」页：版本、检查更新、更新日志，以及原来「更多」菜单里的入口都在这一页。
    internal sealed partial class SettingsForm
    {
        internal const int AboutPage = 8; // --settings:8 直开本页
        private readonly AppUpdates _updates;
        private Label _aboutVersion, _aboutHeading, _aboutHint, _aboutNotes, _aboutDiag;
        private Panel _aboutScroll;
        private RoundButton _aboutCheck, _aboutPrimary, _aboutLater, _aboutSkip;
        private CheckBox _cbAutoUpdate;
        private AppRelease _displayed;

        // 导航栏底部只显示版本号；检查更新在「关于与更新」页。
        private void AddVersionLabel()
        {
            _nav.Controls.Add(new Label {
                Bounds = new Rectangle(0, Scale(12) + NavItems.Length * Scale(44) + Scale(8), _nav.Width, Scale(24)),
                Text = UpdateVersionText(), Font = _fDesc, ForeColor = P.Sub,
                TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Default
            });
            _updates.Changed += UpdatesChanged;
            // 下载期间关掉设置窗即取消重启（见 AppUpdates.Install）。
            FormClosed += delegate { if (_updates.Installing) _updates.CancelRestart = true; };
        }

        private void UpdatesChanged()
        {
            if (IsDisposed || Disposing) return;
            _nav.Invalidate();
            RefreshAbout();
        }

        internal static string UpdateVersionText()
        {
            return "v" + BuildVersion.Number + (BuildVersion.Label.EndsWith("-preview", StringComparison.Ordinal) ? "  预览版" : "");
        }

        private static void OpenLink(string url)
        {
            try { Process.Start(url); }
            catch (Exception) { MessageBox.Show("无法打开链接，请在浏览器中访问\n" + url, Brand.DisplayName); }
        }

        // ---------- 页 8 关于与更新 ----------

        private void BuildAbout()
        {
            AddPageTitle("关于与更新");
            _displayed = null;
            _aboutCheck = NewButton("检查更新", Scale(104), false);
            _aboutCheck.TabStop = true;
            _aboutCheck.AccessibleRole = AccessibleRole.PushButton;
            _aboutCheck.Click += delegate { _updates.Check(true); };
            _aboutVersion = AddRow("当前版本", "", _aboutCheck, false);

            AddReleaseBlock();

            _cbAutoUpdate = NewCheck(_updates.State.Automatic);
            AddRow("自动检查更新", "默认关闭。开启后每天在后台检查一次，有新版本时在左侧「关于与更新」旁标记", _cbAutoUpdate, false);
            _cbAutoUpdate.CheckedChanged += delegate { SetAutoUpdate(_cbAutoUpdate.Checked); };

            RoundButton release = NewButton("打开发布页", Scale(96), false);
            AddRow("发布页", "安装包来自 GitHub，下载后校验 SHA-256，未做发布者签名", release, false);
            release.Click += delegate { OpenLink(AppRelease.Repo + "/releases/latest"); };

            RoundButton guide = NewButton("查看指南", Scale(96), false);
            AddRow("使用指南", "功能说明、快记写法与常见问题", guide, false);
            guide.Click += delegate { OpenLink(AppRelease.Repo + "/blob/main/docs/guide.md"); };

            RoundButton feedback = NewButton("反馈问题", Scale(96), false);
            AddRow("问题反馈", "在 GitHub Issues 提交建议或报告问题", feedback, false);
            feedback.Click += delegate { OpenLink(AppRelease.Repo + "/issues"); };

            RoundButton copy = NewButton("复制", Scale(64), false);
            _aboutDiag = AddRow("诊断信息", "版本、系统环境和检查时间，不含日程和设置", copy, false);
            copy.Click += delegate
            {
                try { Clipboard.SetText(Diagnostics()); _aboutDiag.Text = "已复制到剪贴板"; }
                catch (Exception) { _aboutDiag.Text = "剪贴板不可用，请重试"; }
            };
            RefreshAbout();
        }

        // 可获得焦点的日志面板：滚轮消息发给焦点控件，鼠标停进日志区时焦点交给它，滚轮先滚动日志。
        private sealed class LogPanel : Panel
        {
            internal LogPanel() { SetStyle(ControlStyles.Selectable, true); TabStop = false; }
        }

        // 状态标题、可滚动的更新日志，底部一行是提示和操作按钮。
        private void AddReleaseBlock()
        {
            int padL = Scale(28), padR = Scale(24), width = _content.Width - padL - padR;
            _aboutHeading = new Label {
                Font = AddFont(new Font(_fTitle, FontStyle.Bold)), ForeColor = P.Text, BackColor = P.Back,
                AutoSize = true, UseMnemonic = false, Location = new Point(padL, _rowY + Scale(9))
            };
            _content.Controls.Add(_aboutHeading);

            // 鼠标停进日志区时把焦点交给它，滚轮先滚动日志；点回页面其余部分恢复滚动整页。
            _aboutScroll = new LogPanel {
                AutoScroll = true, BackColor = P.Back, Bounds = new Rectangle(padL, _rowY + Scale(32), width, Scale(112))
            };
            _aboutScroll.MouseEnter += delegate { _aboutScroll.Focus(); };
            _aboutNotes = new Label {
                AccessibleName = "更新日志", AutoSize = true, UseMnemonic = false, Font = _fCtl,
                MaximumSize = new Size(width - SystemInformation.VerticalScrollBarWidth - Scale(24), 0),
                ForeColor = P.Text, BackColor = P.Back, Location = new Point(Scale(10), Scale(8))
            };
            _aboutScroll.Controls.Add(_aboutNotes);
            _content.Controls.Add(_aboutScroll);

            int stripTop = _aboutScroll.Bottom + Scale(8), later = Scale(76), skip = Scale(76), primary = Scale(96), gap = Scale(8);
            _aboutHint = new Label {
                Font = _fDesc, ForeColor = P.Sub, BackColor = P.Back, AutoEllipsis = true, UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Bounds = new Rectangle(padL, stripTop, width - later - gap - skip - gap - primary - gap, Scale(34))
            };
            _aboutPrimary = NewButton("确认更新", primary, true);
            _aboutPrimary.Bounds = new Rectangle(padL + width - primary, stripTop + Scale(2), primary, Scale(30));
            _aboutSkip = NewButton("跳过此版", skip, false);
            _aboutSkip.Bounds = new Rectangle(_aboutPrimary.Left - gap - skip, stripTop + Scale(2), skip, Scale(30));
            _aboutLater = NewButton("明天提醒", later, false);
            _aboutLater.Bounds = new Rectangle(_aboutSkip.Left - gap - later, stripTop + Scale(2), later, Scale(30));
            foreach (RoundButton button in new[] { _aboutPrimary, _aboutSkip, _aboutLater })
            {
                button.TabStop = true;
                button.AccessibleRole = AccessibleRole.PushButton;
                button.Visible = false;
                _content.Controls.Add(button);
            }
            _aboutPrimary.Click += delegate
            {
                if (_updates.Installing || _updates.Checking || _displayed == null || !_displayed.NewerThan(BuildVersion.Label)) return;
                if (_displayed.Digest == null) OpenLink(_displayed.Notes);
                else if (_displayed == _updates.Latest)
                    _updates.Install(this, delegate {
                        Close();
                        if (_clock != null && !_clock.IsDisposed) _clock.Close();
                    });
            };
            _aboutLater.Click += delegate { DeferRelease(false); };
            _aboutSkip.Click += delegate { DeferRelease(true); };

            Label sep = new Label {
                BackColor = P.Border, Location = new Point(padL, stripTop + Scale(34) + Scale(7)), Size = new Size(width, 1)
            };
            _content.Controls.Add(sep);
            _content.Controls.Add(_aboutHint);
            _rowY = sep.Bottom;
        }

        private void SetAutoUpdate(bool value)
        {
            if (_building || _updates.State.Automatic == value) return;
            _updates.State.SetAutomatic(value);
            if (!_updates.Save()) _updates.State.SetAutomatic(!value);
            _cbAutoUpdate.Checked = _updates.State.Automatic;
            _updates.Refresh();
        }

        private void DeferRelease(bool skip)
        {
            string tag = _updates.State.Known;
            _updates.Defer(skip);
            if (_updates.Status != null) return;
            _aboutHint.Text = skip ? "已跳过 " + tag + "，仍可手动更新。" : "明天再提醒，仍可手动更新。";
        }

        private void RefreshAbout()
        {
            if (IsDisposed || Disposing || _aboutHeading == null || _aboutHeading.IsDisposed) return;
            var u = _updates;
            var r = u.Checking ? null : u.Latest;
            bool upgrade = r != null && r.NewerThan(BuildVersion.Label);
            bool busy = u.Checking || u.Installing;
            // 上次检查到的新版本只留有版本号；重启后仍提示，更新日志要重新检查才有。
            string known = u.State.Known;
            bool knownNewer = r == null && known.Length > 0 && new AppRelease(known, null).NewerThan(BuildVersion.Label);
            _aboutHeading.Text = u.Installing ? "正在下载并校验…" : u.Checking ? "正在检查更新…" :
                r != null ? (upgrade ? "发现新版本 " + r.Tag : BuildVersion.Label != BuildVersion.Number ? "刻豆预览版" : "已是最新版本") :
                u.Status != null ? "暂时无法检查更新" : knownNewer ? "发现新版本 " + known : "尚未检查更新";
            if (_displayed != r || r == null)
            {
                _aboutNotes.Text = u.Checking ? "正在获取版本信息…" : r == null ? u.Status ?? (knownNewer
                    ? "上次检查发现 " + known + "。点击「检查更新」获取更新日志。" : "点击「检查更新」获取最新正式版的更新日志。") :
                    string.IsNullOrWhiteSpace(r.ChangeLog) ? "该版本暂无更新说明。" : r.ChangeLog;
                _aboutScroll.AutoScrollPosition = Point.Empty;
                _displayed = r;
            }
            _aboutVersion.Text = UpdateVersionText() + (u.CheckTime == "尚未检查" ? " · 尚未检查更新" : " · 上次检查 " + u.CheckTime);
            // 检查失败的原因已经写在日志区，这里只在有检查结果时补充提示。
            _aboutHint.Text = u.Installing ? "关闭设置窗口将取消本次重启。" : r == null ? "" :
                u.Status ?? (!upgrade ? "" : r.Digest == null ? "缺少校验信息，请在发布页手动下载。" :
                "下载并重启刻豆，保留日程和设置。");
            _aboutCheck.Enabled = !busy;
            _aboutCheck.Text = u.Installing ? "正在更新…" : u.Checking ? "正在检查…" : r == null && u.Status == null ? "检查更新" : "重新检查";
            _aboutCheck.AccessibleName = _aboutCheck.Text;
            bool offer = upgrade && !busy;
            _aboutLater.Visible = _aboutSkip.Visible = _aboutPrimary.Visible = offer;
            if (r != null)
            {
                _aboutPrimary.Text = r.Digest != null ? "确认更新" : "手动下载";
                _aboutPrimary.AccessibleName = _aboutPrimary.Text;
                _aboutPrimary.Primary = r.Digest != null;
                _aboutPrimary.Invalidate();
            }
            _aboutCheck.Invalidate();
        }

        internal string Diagnostics()
        {
            // Whitelist only. In particular, never include settings, paths, server URLs or exception messages.
            return Brand.FullName + " " + BuildVersion.Label + " (" + BuildVersion.Commit + ")\r\n" +
                "MCP Bridge " + BridgeVersion() + "\r\nWindows Build " + TaskbarLayout.WindowsBuild +
                (Environment.Is64BitOperatingSystem ? " (64-bit)" : " (32-bit)") + "\r\nCLR " + Environment.Version +
                "\r\nDPI " + Math.Round(_s * 96) + "\r\n最近检查 " + _updates.CheckTime;
        }

        private static string BridgeVersion()
        {
            try
            {
                string path = Path.Combine(Path.GetDirectoryName(typeof(AppRelease).Assembly.Location), UpdateJob.Bridge);
                if (!File.Exists(path)) return "未安装";
                string v = FileVersionInfo.GetVersionInfo(path).ProductVersion;
                if (v == "0.0.0.0") return "旧版，未标注版本";
                return v == BuildVersion.Label ? UpdateVersionText() : "版本与主程序不一致";
            }
            catch (Exception) { return "无法读取版本"; }
        }
    }
}
