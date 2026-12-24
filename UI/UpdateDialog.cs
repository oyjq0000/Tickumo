using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed class UpdateDialog : ThemedDialog
    {
        private readonly AppUpdates _updates;
        private readonly Label _heading, _section, _hint;
        private readonly Label _notes;
        private readonly Panel _scroll;
        private readonly RoundButton _action;
        private readonly LinkLabel _more;
        private readonly ThemedMenu _menu;
        private AppRelease _displayed;

        internal UpdateDialog(AppUpdates updates) : base("软件更新", 434, 374)
        {
            _updates = updates;
            var icon = new Panel { Bounds = Box(22, 55, 43, 43) };
            icon.Paint += delegate(object sender, PaintEventArgs e) { e.Graphics.DrawIcon(AppIcon.Shared, icon.ClientRectangle); };
            Controls.Add(icon);
            _heading = Caption("", 78, 50, 335, 27, _fTitle, P.Text);
            Caption("当前版本  " + VersionText(), 78, 77, 335, 21, _fSub, P.Sub);
            _section = Caption("更新日志", 22, 119, 390, 23, RegFont(new Font(_fText, FontStyle.Bold)), P.Text);
            _scroll = new Panel { AutoScroll = true, Bounds = Box(22, 150, 390, 123), BackColor = P.Back };
            _notes = new Label {
                AccessibleName = "更新日志", AutoSize = true, UseMnemonic = false, Font = _fText,
                MaximumSize = new Size(_scroll.Width - SystemInformation.VerticalScrollBarWidth - Scale(4), 0),
                ForeColor = P.Text, BackColor = P.Back
            };
            _scroll.Controls.Add(_notes);
            Controls.Add(_scroll);
            _hint = Caption("", 22, 280, 390, 27, _fSub, P.Sub);
            _menu = new ThemedMenu(this);
            _more = new LinkLabel {
                Text = "更多", AccessibleName = "更多更新选项", Bounds = Box(20, 324, 48, 30),
                LinkBehavior = LinkBehavior.HoverUnderline, LinkColor = P.Sub, ActiveLinkColor = P.Accent,
                Font = _fText, TextAlign = ContentAlignment.MiddleLeft, TabIndex = 0
            };
            _more.LinkClicked += delegate { ShowMenu(); };
            Controls.Add(_more);
            _action = NewBtn("确认更新", 104, true);
            _action.Bounds = Box(308, 323, 104, 32);
            _action.Visible = _more.Visible = false;
            _action.AccessibleRole = AccessibleRole.PushButton;
            _action.TabStop = true;
            _action.TabIndex = 1;
            _action.Click += delegate {
                if (_updates.Installing || _updates.Checking) return;
                if (_displayed == null) _updates.Check(true);
                else if (!_displayed.NewerThan(BuildVersion.Label)) Close();
                else if (_displayed.Digest == null) OpenReleaseLink(_displayed.Notes);
                else if (_displayed == _updates.Latest) _updates.Install(this);
            };
            Controls.Add(_action);
            _updates.Changed += RefreshContent;
            Shown += delegate { _updates.Check(true); RefreshContent(); };
            FormClosed += delegate { if (_updates.Installing) _updates.CancelRestart = true; };
        }

        private Rectangle Box(int x, int y, int w, int h)
        {
            return new Rectangle(Scale(x), Scale(y), Scale(w), Scale(h));
        }

        private Label Caption(string text, int x, int y, int width, int height, Font font, Color color)
        {
            var label = new Label {
                Bounds = Box(x, y, width, height), Text = text, Font = font, ForeColor = color,
                UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft
            };
            Controls.Add(label);
            return label;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(P.Border))
                e.Graphics.DrawLine(pen, Scale(22), Scale(311), Scale(412), Scale(311));
        }

        private void RefreshContent()
        {
            if (IsDisposed || Disposing) return;
            var u = _updates;
            var r = u.Checking ? null : u.Latest;
            bool upgrade = r != null && r.NewerThan(BuildVersion.Label);
            bool busy = u.Checking || u.Installing;
            _heading.Text = u.Installing ? "正在下载并校验…" : u.Checking ? "正在检查更新…" :
                r == null ? "暂时无法检查更新" : upgrade ? "发现新版本 " + r.Tag :
                BuildVersion.Label != BuildVersion.Number ? "刻豆预览版" : "已是最新版本";
            _section.Text = r == null || upgrade || r.Tag == "v" + BuildVersion.Number ? "更新日志" : "更新日志   " + r.Tag;
            if (_displayed != r || r == null)
            {
                _notes.Text = u.Checking ? "正在获取版本信息…" : r == null ? u.Status ?? "请稍后重试。" :
                    string.IsNullOrWhiteSpace(r.ChangeLog) ? "该版本暂无更新说明。" : r.ChangeLog;
                _scroll.AutoScrollPosition = Point.Empty;
                _displayed = r;
            }
            _hint.Text = u.Installing ? "关闭此窗口将取消本次重启。" : r == null ? "" :
                u.Status ?? (!upgrade ? "" : r.Digest == null ? "缺少安装包校验信息，请前往发布页手动下载。" :
                "确认后将下载并重启刻豆，保留日程和设置。");
            _more.Visible = !busy;
            _action.Visible = !busy;
            _action.Text = r == null ? "重新检查" : !upgrade ? "关闭" :
                r.Digest != null ? "确认更新" : "手动下载";
            _action.AccessibleName = _action.Text;
            _action.Primary = upgrade && r.Digest != null;
            _action.NeutralBg = P.BtnBg;
            _action.NeutralBorder = P.Border;
            _action.TextC = _action.Primary ? Color.White : P.Text;
            _action.Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.PageDown || keyData == Keys.PageUp)
            {
                int delta = Math.Max(1, _scroll.Height - _notes.Font.Height);
                int top = -_scroll.AutoScrollPosition.Y + (keyData == Keys.PageDown ? delta : -delta);
                _scroll.AutoScrollPosition = new Point(0, Math.Max(0, top));
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ShowMenu()
        {
            var u = _updates;
            _menu.ResetItems(P, _s);
            _menu.ActionItem("每天自动检查", "\uE895", delegate {
                u.State.Automatic = !u.State.Automatic;
                if (!u.Save()) u.State.Automatic = !u.State.Automatic;
                u.Refresh();
            }, active: u.State.Automatic);
            if (_displayed != null && _displayed.NewerThan(BuildVersion.Label))
            {
                _menu.ActionItem("明天提醒", "\uE823", delegate { Defer(false); });
                _menu.ActionItem("跳过此版", "\uE711", delegate { Defer(true); });
            }
            _menu.Divider();
            _menu.ActionItem("打开发布页", "\uE896", delegate {
                OpenReleaseLink(_displayed == null ? AppRelease.Repo + "/releases/latest" : _displayed.Notes);
            }, hint: "安装包来自 GitHub，下载后校验 SHA-256，未做发布者签名");
            _menu.ActionItem("复制诊断信息", "\uE8C8", delegate {
                try { Clipboard.SetText(Diagnostics()); _hint.Text = "已复制版本、系统环境和检查时间。"; }
                catch (Exception) { _hint.Text = "剪贴板不可用，请重试。"; }
            });
            _menu.ActionItem("使用指南", "\uE897", delegate { OpenReleaseLink(AppRelease.Repo + "/blob/main/docs/guide.md"); });
            _menu.ActionItem("反馈问题", "\uE939", delegate { OpenReleaseLink(AppRelease.Repo + "/issues"); });
            _menu.Show(_more, new Point(0, 0), ToolStripDropDownDirection.AboveRight);
        }

        private void Defer(bool skip)
        {
            _updates.Defer(skip);
            if (_updates.Status == null) Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_updates != null) _updates.Changed -= RefreshContent;
                if (_menu != null) _menu.Dispose();
            }
            base.Dispose(disposing);
        }

        private void OpenReleaseLink(string url)
        {
            try { Process.Start(url); }
            catch (Exception) { MessageBox.Show(this, "无法打开链接，请在浏览器中访问\n" + url, Brand.DisplayName); }
        }

        internal static string VersionText()
        {
            return "v" + BuildVersion.Number + (BuildVersion.Label.EndsWith("-preview", StringComparison.Ordinal) ? "  预览版" : "");
        }

        private static string BridgeVersion()
        {
            try
            {
                string path = Path.Combine(Path.GetDirectoryName(typeof(AppRelease).Assembly.Location), UpdateJob.Bridge);
                if (!File.Exists(path)) return "未安装";
                string v = FileVersionInfo.GetVersionInfo(path).ProductVersion;
                if (v == "0.0.0.0") return "旧版，未标注版本";
                return v == BuildVersion.Label ? VersionText() : "版本与主程序不一致";
            }
            catch (Exception) { return "无法读取版本"; }
        }

        internal string Diagnostics()
        {
            // Whitelist only. In particular, never include settings, paths, server URLs or exception messages.
            return Brand.FullName + " " + BuildVersion.Label + " (" + BuildVersion.Commit + ")\r\n" +
                "MCP Bridge " + BridgeVersion() + "\r\nWindows Build " + TaskbarLayout.WindowsBuild +
                (Environment.Is64BitOperatingSystem ? " (64-bit)" : " (32-bit)") + "\r\nCLR " + Environment.Version +
                "\r\nDPI " + Math.Round(_s * 96) + "\r\n最近检查 " + _updates.CheckTime;
        }
    }
}
