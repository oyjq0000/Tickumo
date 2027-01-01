using System;
using System.Drawing;
using System.Windows.Forms;

namespace ChinaClock
{
    // 只在用户点「检查更新」或「查看更新」时打开。日志独立滚动，提示与操作留在底部。
    internal sealed class UpdateDialog : ThemedDialog
    {
        private readonly AppUpdates _updates;
        private readonly Panel _scroll;
        private readonly Label _notes, _hint, _line;
        private readonly RoundButton _primary, _later, _skip, _retry;

        private sealed class LogPanel : Panel
        {
            internal LogPanel() { SetStyle(ControlStyles.Selectable, true); }
        }

        internal UpdateDialog(AppUpdates updates) : base("检查更新", 560, 200)
        {
            _updates = updates;
            ShowInTaskbar = false;
            _scroll = new LogPanel { AutoScroll = true, BackColor = P.Back, TabStop = true };
            _notes = new Label {
                AccessibleName = "更新日志", UseMnemonic = false, AutoSize = true,
                Font = _fText, ForeColor = P.Text, BackColor = P.Back
            };
            _scroll.Controls.Add(_notes);
            _line = new Label { BackColor = P.Border, Height = 1 };
            _hint = new Label {
                UseMnemonic = false, Font = _fSub, ForeColor = P.Sub,
                TextAlign = ContentAlignment.MiddleLeft
            };
            _retry = NewBtn("重新检查", 84, false);
            _retry.Quiet = true;
            _retry.Click += delegate { _updates.Check(true); };
            _later = NewBtn("明天提醒", 84, false);
            _later.Click += delegate { Defer(false); };
            _skip = NewBtn("跳过此版", 84, false);
            _skip.Click += delegate { Defer(true); };
            _primary = NewBtn("确认更新", 100, true);
            _primary.Click += delegate { Confirm(); };
            Controls.AddRange(new Control[] { _scroll, _line, _hint, _retry, _later, _skip, _primary });
            Shown += delegate { _scroll.Focus(); };
            FormClosed += delegate { if (_updates.Installing) _updates.CancelRestart = true; };
            Disposed += delegate { _updates.Changed -= ShowStatus; };
        }

        protected override void OnLoad(EventArgs e)
        {
            _updates.Changed += ShowStatus;
            ShowStatus();
            base.OnLoad(e);
        }

        private void Confirm()
        {
            var release = _updates.Latest;
            if (_updates.Installing || _updates.Checking || release == null || !release.NewerThan(BuildVersion.Label)) return;
            if (release.Digest == null) SettingsForm.OpenLink(release.Notes);
            else _updates.Install(this, delegate { DialogResult = DialogResult.OK; });
        }

        private void Defer(bool skip)
        {
            if (_updates.Installing || _updates.Checking) return;
            _updates.Defer(skip);
            if (_updates.Status == null) Close();
        }

        private void ShowStatus()
        {
            if (IsDisposed || Disposing) return;
            var u = _updates;
            var release = u.Checking ? null : u.Latest;
            bool newer = release != null && release.NewerThan(BuildVersion.Label);
            bool busy = u.Checking || u.Installing;
            bool verified = newer && release.Digest != null;
            bool older = release != null && !newer && release.Tag != "v" + BuildVersion.Number;
            Text = u.Installing ? "正在下载并校验…" : u.Checking ? "正在检查更新…" :
                release == null ? "暂时无法检查更新" : newer ? SettingsForm.ReleaseNotice(release.Tag) :
                older ? "暂无新版本" : "已是最新版本";
            string notes = u.Checking ? "正在获取版本信息…" : release == null ? u.Status ?? "请稍后重试。" :
                string.IsNullOrWhiteSpace(release.ChangeLog) ? "该版本暂无更新说明。" : release.ChangeLog;
            if (_notes.Text != notes)
            {
                _scroll.AutoScrollPosition = Point.Empty;
                _notes.Text = notes;
            }
            _notes.ForeColor = !busy && release == null ? P.Warning : P.Text;
            _hint.Text = u.Installing ? "关闭此窗口将取消重启。" : release == null ? "" :
                u.Status ?? (older ? "以上是正式版 " + release.Tag + " 的更新说明。" :
                !newer ? "" : verified ? "更新后自动重启，保留日程和设置。" : "缺少校验信息，请在发布页手动下载。");
            _hint.ForeColor = u.Status != null ? P.Warning : P.Sub;
            _primary.Text = verified ? "确认更新" : "手动下载";
            _primary.Primary = verified;
            _primary.Invalidate();
            _primary.Visible = _later.Visible = _skip.Visible = newer && !busy;
            _retry.Visible = !busy;
            LayoutDetails(newer, busy);
            Invalidate();
        }

        private void LayoutDetails(bool newer, bool busy)
        {
            Rectangle area = Screen.FromControl(Owner ?? this).WorkingArea;
            int width = Math.Min(Scale(560), Math.Min(area.Width, Owner == null ? area.Width : Owner.Width));
            bool compact = width < Scale(424);
            int pad = Scale(compact ? 12 : 20), gap = Scale(compact ? 4 : 8);
            int inner = width - 2 * pad;
            _retry.Width = _later.Width = _skip.Width = Scale(compact ? 66 : 84);
            _primary.Width = Scale(compact ? 76 : 100);
            _notes.MaximumSize = new Size(inner - SystemInformation.VerticalScrollBarWidth - gap, 0);
            int top = Scale(58);
            int hintHeight = _hint.Text.Length == 0 ? 0 : Scale(36);
            int footer = hintHeight + (busy ? Scale(10) : Scale(58));
            int height = Owner == null ? area.Height : Math.Min(area.Height, Owner.Height);
            int maxLog = Math.Min(Scale(310), height - top - footer - Scale(24));
            int logHeight = Math.Max(Scale(40), Math.Min(maxLog, _notes.Height + Scale(6)));
            _scroll.Bounds = new Rectangle(pad, top, inner, logHeight);
            _line.SetBounds(pad, _scroll.Bottom + gap, inner, 1);
            _hint.Bounds = new Rectangle(pad, _line.Bottom + Scale(2), inner, hintHeight);
            int bottom = _line.Bottom + footer;
            int y = bottom - Scale(16) - _primary.Height;
            _primary.Location = new Point(width - pad - _primary.Width, y);
            _skip.Location = new Point(_primary.Left - gap - _skip.Width, y);
            _later.Location = new Point(_skip.Left - gap - _later.Width, y);
            _retry.Location = new Point(newer ? pad : width - pad - _retry.Width, y);
            _retry.Quiet = newer;
            if (ClientSize.Width != width || ClientSize.Height != bottom)
            {
                ResizeClient(width, bottom);
                if (Visible && Owner != null) CenterOnOwner();
            }
        }
    }
}
