using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace ChinaClock
{
    // 「关于与更新」页：版本与检查更新、开机自启、官网入口，以及各处的位置重置和恢复默认。
    internal sealed partial class SettingsForm
    {
        internal const int AboutPage = 5; // --settings:5 直开本页；导航最后一项
        private readonly AppUpdates _updates;
        private Label _aboutVersion, _aboutHeading, _aboutHint, _aboutNotes, _aboutSep;
        private Panel _aboutScroll;
        private RoundButton _aboutCheck, _aboutPrimary, _aboutLater, _aboutSkip;
        private CheckBox _cbAutoUpdate, _cbAutoStart;
        private AppRelease _displayed;
        // 结果区打开页面时收起，点「检查更新」后才展开；展开时下方的行整体下移。
        private bool _aboutShown;
        private int _aboutBlockTop;
        private List<Control> _aboutFrame, _aboutBelow;
        private List<int> _aboutBelowTop;

        // 导航底部只有版本号。换肤时重建，颜色和字体跟着主题走。
        private void AddNavFooter()
        {
            while (_nav.Controls.Count > 0)
            {
                Control old = _nav.Controls[0];
                _nav.Controls.RemoveAt(0);
                old.Dispose();
            }
            _nav.Controls.Add(new Label {
                Bounds = new Rectangle(0, _nav.Height - Scale(12) - Scale(24), _nav.Width, Scale(24)),
                Text = UpdateVersionText(), Font = _fDesc, ForeColor = P.Sub,
                TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Default
            });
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

        // 预览版把同版本号的正式版也算作可更新（见 AppRelease.NewerThan）。这时说「正式版已发布」，
        // 免得当前版本和「发现的新版本」是同一个版本号。
        internal static string ReleaseNotice(string tag)
        {
            bool preview = BuildVersion.Label.EndsWith("-preview", StringComparison.Ordinal);
            return preview && tag == "v" + BuildVersion.Number ? "正式版 " + tag + " 已发布" : "发现新版本 " + tag;
        }

        private static void OpenLink(string url)
        {
            try { Process.Start(url); }
            catch (Exception) { MessageBox.Show("无法打开链接，请在浏览器中访问\n" + url, Brand.DisplayName); }
        }

        // ---------- 页 5 关于与更新 ----------

        private void BuildAbout()
        {
            AddPageTitle("关于与更新");
            _displayed = null;
            _aboutCheck = NewButton("检查更新", Scale(104), false);
            _aboutCheck.TabStop = true;
            _aboutCheck.AccessibleRole = AccessibleRole.PushButton;
            _aboutCheck.Click += delegate { _updates.Check(true); };
            _aboutVersion = _sheet.AddRow("当前版本", _aboutCheck, status: "");

            AddReleaseBlock();

            _cbAutoUpdate = NewCheck(_updates.State.Automatic);
            _sheet.AddRow("自动检查更新", _cbAutoUpdate, "每天在后台检查一次。发现新版本时，「关于与更新」旁会出现圆点，下载前仍需确认。");
            _cbAutoUpdate.CheckedChanged += delegate { SetAutoUpdate(_cbAutoUpdate.Checked); };

            _cbAutoStart = NewCheck(ClockForm.IsAutoStart());
            _cbAutoStart.AccessibleName = "开机自启";
            _sheet.AddRow("开机自启", _cbAutoStart);
            _cbAutoStart.CheckedChanged += delegate { SetAutoStart(_cbAutoStart.Checked); };

            RoundButton site = NewButton("打开", Scale(96), false);
            site.AccessibleName = "打开官网";
            _sheet.AddRow("官网", site);
            site.Click += delegate { OpenLink(AppRelease.Site); };

            RoundButton reset = NewButton("重置", Scale(96), false);
            reset.AccessibleName = "重置";
            _sheet.AddRow("重置", reset, "可单独重置窗口位置，也可以恢复全部设置。选择并确认后才会生效。");
            reset.Click += delegate
            {
                CommitCalendarFont();
                using (var dialog = new ResetDialog(_clock, Retheme)) dialog.ShowDialog(this);
            };
            RefreshAbout();
        }

        // 开机自启的开关只写注册表里的启动项；自动检查更新同理，只写 updates.json。
        private void SetAutoStart(bool value)
        {
            if (_building || ClockForm.IsAutoStart() == value) return;
            ClockForm.SetAutoStart(value);
        }

        // 可获得焦点的日志面板：滚轮消息发给焦点控件，鼠标停进日志区时焦点交给它，滚轮先滚动日志。
        private sealed class LogPanel : Panel
        {
            internal LogPanel() { SetStyle(ControlStyles.Selectable, true); TabStop = false; }
        }

        // 结果区：状态标题、可滚动的更新日志、操作条（提示和按钮），底部 1px 分隔线。
        private void AddReleaseBlock()
        {
            int padL = Scale(28), padR = Scale(24), width = _pageWidth - padL - padR;
            _aboutBlockTop = _rowY;
            _aboutHeading = new Label {
                Font = _fHeading, ForeColor = P.Text, BackColor = P.Back,
                AutoSize = true, UseMnemonic = false, Location = new Point(padL, 0)
            };
            _content.Controls.Add(_aboutHeading);

            // 鼠标停进日志区时把焦点交给它，滚轮先滚动日志；点回页面其余部分恢复滚动整页。
            _aboutScroll = new LogPanel { AutoScroll = true, BackColor = P.Back, Bounds = new Rectangle(padL, 0, width, Scale(112)) };
            _aboutScroll.MouseEnter += delegate { _aboutScroll.Focus(); };
            _aboutNotes = new Label {
                AccessibleName = "更新日志", AutoSize = true, UseMnemonic = false, Font = _fCtl,
                MaximumSize = new Size(width - SystemInformation.VerticalScrollBarWidth - Scale(24), 0),
                ForeColor = P.Text, BackColor = P.Back, Location = new Point(Scale(10), Scale(8))
            };
            _aboutScroll.Controls.Add(_aboutNotes);
            _content.Controls.Add(_aboutScroll);

            int later = Scale(76), skip = Scale(76), primary = Scale(96), gap = Scale(8);
            _aboutHint = new Label {
                Font = _fDesc, ForeColor = P.Sub, BackColor = P.Back, AutoEllipsis = true, UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Bounds = new Rectangle(padL, 0, width - later - gap - skip - gap - primary - gap, Scale(34))
            };
            _aboutPrimary = NewButton("确认更新", primary, true);
            _aboutPrimary.Bounds = new Rectangle(padL + width - primary, 0, primary, Scale(30));
            _aboutSkip = NewButton("跳过此版", skip, false);
            _aboutSkip.Bounds = new Rectangle(_aboutPrimary.Left - gap - skip, 0, skip, Scale(30));
            _aboutLater = NewButton("明天提醒", later, false);
            _aboutLater.Bounds = new Rectangle(_aboutSkip.Left - gap - later, 0, later, Scale(30));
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

            _aboutSep = new Label { BackColor = P.Border, Location = new Point(padL, 0), Size = new Size(width, 1) };
            _content.Controls.Add(_aboutSep);
            _content.Controls.Add(_aboutHint);
            _aboutFrame = new List<Control> { _aboutHeading, _aboutScroll, _aboutHint, _aboutSep };
            // 下面的行先按收起时的位置排，展开时再整体下移。
            _rowY = _aboutBlockTop;
        }

        // 页面建完后登记结果区下方的行，之后展开或收起只移动这些行。
        private void FinishAboutLayout()
        {
            _aboutBelow = new List<Control>();
            _aboutBelowTop = new List<int>();
            foreach (Control c in _content.Controls)
                if (!_aboutFrame.Contains(c) && c != _aboutPrimary && c != _aboutSkip && c != _aboutLater && c.Top >= _aboutBlockTop)
                {
                    _aboutBelow.Add(c);
                    _aboutBelowTop.Add(c.Top - _aboutBlockTop);
                }
            LayoutReleaseBlock();
        }

        // 结果区按内容定高：日志短时不留空框，没有提示和按钮时不留空的操作条。
        private void LayoutReleaseBlock()
        {
            if (_aboutFrame == null) return;
            // 页面滚动后子控件的 Top 是视口坐标，_aboutBlockTop 是未滚动时的内容坐标。
            // 整批排好再恢复布局，避免逐行移动时滚动条提前收起。
            _content.SuspendLayout();
            try { PositionReleaseBlock(_aboutBlockTop + _content.AutoScrollPosition.Y); }
            finally { _content.ResumeLayout(); }
        }

        private void PositionReleaseBlock(int top)
        {
            int height = 0;
            foreach (Control c in _aboutFrame) c.Visible = _aboutShown;
            if (_aboutShown)
            {
                _aboutHeading.Top = top + Scale(9);
                _aboutScroll.Top = top + Scale(32);
                int lines = _aboutNotes.Text.Length == 0 ? 0 : Math.Max(_aboutNotes.Height,
                    TextRenderer.MeasureText(_aboutNotes.Text, _aboutNotes.Font, new Size(_aboutNotes.MaximumSize.Width, int.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl).Height);
                _aboutScroll.Height = Math.Min(Scale(112), Math.Max(Scale(24), lines + Scale(16)));
                // 按钮和提示文字共用一条操作条；都没有时不占高度。
                bool strip = _aboutPrimary.Visible || _aboutHint.Text.Length > 0;
                _aboutHint.Visible = _aboutHint.Text.Length > 0;
                _aboutHint.Top = _aboutScroll.Bottom + Scale(8);
                _aboutPrimary.Top = _aboutSkip.Top = _aboutLater.Top = _aboutHint.Top + Scale(2);
                _aboutSep.Top = (strip ? _aboutHint.Bottom : _aboutScroll.Bottom) + Scale(7);
                height = _aboutSep.Bottom - top;
            }
            if (_aboutBelow == null) return;
            for (int i = 0; i < _aboutBelow.Count; i++)
                _aboutBelow[i].Top = top + height + _aboutBelowTop[i];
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
            // 结果区只在这次运行里查过更新（或正在查）时展开；没展开时，上次查到的新版本只在版本行提一句。
            _aboutShown = busy || r != null || u.Status != null;
            _aboutHeading.Text = u.Installing ? "正在下载并校验…" : u.Checking ? "正在检查更新…" :
                r != null ? (upgrade ? ReleaseNotice(r.Tag) : BuildVersion.Label != BuildVersion.Number ? "刻豆预览版" : "已是最新版本") :
                u.Status != null ? "暂时无法检查更新" : knownNewer ? ReleaseNotice(known) : "尚未检查更新";
            if (_displayed != r || r == null)
            {
                _aboutNotes.Text = u.Checking ? "正在获取版本信息…" : r == null ? u.Status ?? (knownNewer
                    ? "上次检查：" + ReleaseNotice(known) + "。点击「检查更新」获取更新日志。" : "点击「检查更新」获取最新正式版的更新日志。") :
                    string.IsNullOrWhiteSpace(r.ChangeLog) ? "该版本暂无更新说明。" : r.ChangeLog;
                _aboutScroll.AutoScrollPosition = Point.Empty;
                _displayed = r;
            }
            string detail = u.CheckTime == "尚未检查" ? "尚未检查更新" : "上次检查 " + u.CheckTime;
            if (!_aboutShown && knownNewer) detail = ReleaseNotice(known);
            _aboutVersion.Text = UpdateVersionText() + " · " + detail;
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
                // 没有校验信息时退成中性按钮，文字和边框也要跟着换，浅色主题下才不会白字白底。
                bool verified = r.Digest != null;
                _aboutPrimary.Text = verified ? "确认更新" : "手动下载";
                _aboutPrimary.AccessibleName = _aboutPrimary.Text;
                _aboutPrimary.Primary = verified;
                _aboutPrimary.NeutralBg = P.BtnBg;
                _aboutPrimary.NeutralBorder = P.Border;
                _aboutPrimary.TextC = verified ? Color.White : P.Text;
                _aboutPrimary.Invalidate();
            }
            _aboutCheck.Invalidate();
            LayoutReleaseBlock();
        }
    }
}
