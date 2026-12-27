using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace ChinaClock
{
    internal abstract class IcsDialog : ThemedDialog
    {
        protected IcsDialog(string title, int width, int height) : base(title, width, height) { }

        protected Label Caption(Control parent, string value, int x, int y, int w, int h, bool muted)
        {
            var label = new Label { Text = value, Font = muted ? _fSub : _fText, AutoEllipsis = true,
                UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, ForeColor = muted ? P.Sub : P.Text };
            label.SetBounds(Scale(x), Scale(y), Scale(w), Scale(h));
            parent.Controls.Add(label);
            return label;
        }

        protected RoundButton ButtonAt(Control parent, string text, int x, int y, int w, bool primary, Action action)
        {
            var button = NewBtn(text, w, primary);
            button.Location = new Point(Scale(x), Scale(y));
            button.Click += delegate { action(); };
            parent.Controls.Add(button);
            return button;
        }
    }

    internal sealed partial class IcsForm : IcsDialog
    {
        private readonly Control _clock;
        private readonly Panel _manage, _list;
        private readonly RoundButton _refresh, _add;
        private readonly Label _info;

        public IcsForm(Control clock) : base("日历订阅（ICS）", 624, 482)
        {
            _clock = clock;
            _manage = new DbPanel { BackColor = P.Back };
            _manage.SetBounds(Scale(10), Scale(44), Scale(604), Scale(426));
            Controls.Add(_manage);
            Caption(_manage, "在月历和近期日程中只读显示，每 30 分钟自动刷新。", 10, 0, 580, 23, true);
            _list = new DbPanel { AutoScroll = true, BackColor = P.Back };
            _list.SetBounds(Scale(6), Scale(36), Scale(592), Scale(326));
            _manage.Controls.Add(_list);
            _info = Caption(_manage, "", 10, 382, 344, 31, true);
            _refresh = ButtonAt(_manage, "全部刷新", 372, 382, 102, false, delegate
            {
                if (_clock != null) IcsSubscriptions.MaybePoll(_clock, true);
            });
            _add = ButtonAt(_manage, "添加订阅", 484, 382, 110, true, delegate { Edit(null); });
            IcsSubscriptions.Changed += Rebuild;
            Disposed += delegate { IcsSubscriptions.Changed -= Rebuild; };
            Rebuild();
        }

        // 订阅管理和日程预览共用相同的底栏间距。
        private void FitList(Panel page, Control list, params Control[] footer)
        {
            int top = list.Bottom + Scale(16);
            foreach (Control control in footer) control.Top = top;
            page.Height = top + Scale(42);
            ResizeClient(ClientSize.Width, page.Bottom + Scale(12));
        }

        private static string SyncStatus(IcsSource source)
        {
            if (source.View == null)
                return source.Busy ? "正在读取日程…" : source.Error.Length > 0 ? "同步失败" : "等待同步";
            string state = source.Busy ? "正在刷新…" : source.Error.Length > 0 ? "使用上次缓存"
                : source.View.Skipped > 0 ? "部分同步" : "同步成功";
            return state + "  ·  " + source.UpdatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                + "  ·  共 " + source.View.Count + " 项";
        }

        private static string Warning(IcsSource source)
        {
            if (!source.Busy && source.Error.Length > 0) return source.Error;
            return source.View != null && source.View.Skipped > 0
                ? "跳过 " + source.View.Skipped + " 组无法解析或暂不支持的日程" : "";
        }

        private void Rebuild()
        {
            if (IsDisposed || Disposing) return;
            if (_source != null)
            {
                if (IcsSubscriptions.All.Contains(_source)) { UpdatePreview(); return; }
                BackToList();
                return;
            }
            int scroll = -_list.AutoScrollPosition.Y;
            _list.SuspendLayout();
            _list.AutoScrollPosition = Point.Empty;
            while (_list.Controls.Count > 0) _list.Controls[0].Dispose();
            var sources = IcsSubscriptions.All.ToList();
            // 空列表显示引导，已有订阅按实际数量占用一至四行。
            int listHeight = sources.Count == 0 ? 212 : Math.Min(4, sources.Count) * 80 + 6;
            _list.Height = Scale(listHeight);
            FitList(_manage, _list, _info, _refresh, _add);
            bool busy = sources.Any(s => s.Busy);
            _refresh.Visible = sources.Count > 0;
            _refresh.Enabled = !busy && _clock != null;
            _refresh.Text = busy ? "刷新中…" : "全部刷新";
            _info.Text = sources.Count == 0 ? "订阅链接与缓存仅在本机加密保存" : "共 " + sources.Count + " 个订阅 · 最近两个月至未来一年";
            if (sources.Count == 0)
            {
                var empty = new DbPanel { BackColor = P.BtnBg, Dock = DockStyle.Fill };
                _list.Controls.Add(empty);
                var title = Caption(empty, "添加你的第一个日历", 12, 20, 568, 34, false);
                title.TextAlign = ContentAlignment.MiddleCenter;
                title.Font = _fTitle;
                Caption(empty, "从 Google 日历、课程表或其他服务复制 iCal 订阅链接。", 10, 58, 572, 24, true)
                    .TextAlign = ContentAlignment.MiddleCenter;
                Caption(empty, "Google 日历的链接在哪里？", 80, 110, 432, 24, false);
                Caption(empty, "在网页版设置中选择日历，打开「整合日历」，复制 iCal 格式的公开或非公开网址。请妥善保管非公开网址。", 80, 136, 432, 46, true);
            }
            int width = sources.Count > 4 ? 568 : 592;
            for (int i = 0; i < sources.Count; i++)
            {
                IcsSource source = sources[i];
                var row = new DbPanel();
                row.SetBounds(0, Scale(i * 80), Scale(width), Scale(80));
                _list.Controls.Add(row);
                string warning = Warning(source);
                int top = warning.Length == 0 ? 15 : 5;
                row.Paint += delegate(object sender, PaintEventArgs e)
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var pen = new Pen(P.Border))
                        e.Graphics.DrawLine(pen, 0, row.Height - 1, row.Width, row.Height - 1);
                    using (var brush = new SolidBrush(IcsSubscriptions.Colors[source.ColorIndex]))
                        e.Graphics.FillEllipse(brush, Scale(7), Scale(top + 7), Scale(11), Scale(11));
                };
                Caption(row, source.Name, 27, top, width - 272, 24, false);
                var status = Caption(row, SyncStatus(source), 27, top + 25, width - 272, 22, true);
                if (warning.Length > 0) Caption(row, warning, 27, top + 46, width - 272, 21, true).ForeColor = P.Red;
                else if (!source.Busy && source.View != null) status.ForeColor = P.Good;
                if (source.View != null)
                    ButtonAt(row, "查看日程", width - 232, 25, 88, false, delegate { ShowPreview(source, false); }).TextC = P.Accent;
                ButtonAt(row, "编辑", width - 136, 25, 62, false, delegate { Edit(source); });
                ButtonAt(row, "移除", width - 66, 25, 62, false, delegate
                {
                    if (MessageBox.Show(this, "移除「" + source.Name + "」及其本机缓存？远端日历会保留。",
                        "移除订阅", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                    try { IcsSubscriptions.Remove(source); }
                    catch (Exception ex) { MessageBox.Show(this, IcsClient.Error(ex), "移除失败"); }
                }).TextC = P.Red;
            }
            _list.ResumeLayout(true);
            _list.AutoScrollPosition = new Point(0, scroll);
        }

        private void Edit(IcsSource source)
        {
            using (var editor = new IcsEditForm(source))
                if (editor.ShowDialog(this) == DialogResult.OK && source == null)
                {
                    _list.AutoScrollPosition = new Point(0, _list.DisplayRectangle.Height);
                    ShowPreview(editor.Saved, true);
                }
        }
    }

    internal sealed class IcsEditForm : IcsDialog
    {
        private readonly IcsSource _old;
        private readonly TextBox _url, _name;
        private readonly Label _feedback;
        private readonly RoundButton _submit;
        private readonly Panel _colors;
        private int _color;
        internal IcsSource Saved { get; private set; }

        internal IcsEditForm(IcsSource old) : base(old == null ? "添加日历订阅" : "编辑日历订阅", 504, 352)
        {
            _old = old;
            Caption(this, "订阅链接", 20, 50, 174, 23, false);
            _url = Field("订阅链接", 77, old == null || old.Url == null ? "" : old.Url.AbsoluteUri, true);
            var reveal = new CheckBox { Text = "显示链接", AutoSize = true, Font = _fSub, ForeColor = P.Sub };
            reveal.Location = new Point(Scale(406), Scale(51));
            reveal.CheckedChanged += delegate { _url.UseSystemPasswordChar = !reveal.Checked; };
            Controls.Add(reveal);
            Caption(this, "粘贴 HTTPS 或 webcal 链接。Google 日历请复制 iCal 格式的网址。", 20, 112, 462, 22, true);
            Caption(this, "日历名称", 20, 144, 83, 22, false);
            Caption(this, "可选，留空自动读取", 102, 144, 345, 22, true);
            _name = Field("日历名称", 171, old == null ? "" : old.Name, false);
            _name.MaxLength = 48;
            Caption(this, "标记颜色", 20, 216, 80, 32, false);
            _colors = new DbPanel();
            _colors.SetBounds(Scale(108), Scale(216), Scale(276), Scale(34));
            Controls.Add(_colors);
            _color = old != null ? old.ColorIndex : Enumerable.Range(0, IcsSubscriptions.Colors.Length)
                .OrderBy(i => IcsSubscriptions.All.Count(s => s.ColorIndex == i)).First();
            string[] names = { "蓝色", "绿色", "紫色", "橙色", "红色", "青色" };
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                var pick = new DbPanel { Cursor = Cursors.Hand, AccessibleName = names[i] };
                pick.SetBounds(Scale(i * 40), 0, Scale(32), Scale(32));
                pick.Paint += delegate(object sender, PaintEventArgs e)
                {
                    var g = e.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    // Use the same center for the swatch and its ring at every DPI.
                    float size = pick.ClientSize.Width;
                    float inset = Scale(4);
                    using (var brush = new SolidBrush(IcsSubscriptions.Colors[index]))
                        g.FillEllipse(brush, inset, inset, size - 2 * inset, size - 2 * inset);
                    if (index == _color)
                        using (var pen = new Pen(IcsSubscriptions.Colors[index], Scale(2)))
                            g.DrawEllipse(pen, pen.Width / 2, pen.Width / 2, size - pen.Width, size - pen.Width);
                };
                pick.Click += delegate { _color = index; _colors.Invalidate(true); };
                _colors.Controls.Add(pick);
            }
            _feedback = Caption(this, "保存前会验证链接，订阅只在这台电脑上生效。", 20, 252, 465, 38, true);
            ButtonAt(this, "取消", 276, 302, 92, false, Close);
            _submit = ButtonAt(this, old == null ? "添加订阅" : "保存修改", 378, 302, 106, true, Submit);
            Shown += delegate { _url.Focus(); _url.SelectAll(); };
        }

        private TextBox Field(string title, int y, string value, bool secret)
        {
            var text = new TextBox { AccessibleName = title, Text = value, UseSystemPasswordChar = secret, MaxLength = 8192 };
            var wrap = NewTextWrap(text, Scale(464), Scale(31));
            wrap.Location = new Point(Scale(20), Scale(y));
            Controls.Add(wrap);
            return text;
        }

        private void Submit()
        {
            if (!_submit.Enabled) return;
            Uri address;
            try { address = IcsClient.Address(_url.Text); }
            catch (ArgumentException ex) { ShowError(ex.Message); return; }
            if (IcsSubscriptions.Duplicate(address, _old)) { ShowError("这个日历已订阅。"); return; }
            _feedback.Text = "正在读取日历…";
            _feedback.ForeColor = P.Sub;
            _submit.Enabled = _url.Enabled = _name.Enabled = _colors.Enabled = false;
            IcsSubscriptions.Save(this, _old, address, _name.Text, _color, delegate(IcsSource source, string message)
            {
                if (message != null) { ShowError(message); return; }
                Saved = source;
                DialogResult = DialogResult.OK;
                Close();
            });
        }

        private void ShowError(string error)
        {
            _submit.Enabled = _url.Enabled = _name.Enabled = _colors.Enabled = true;
            _feedback.Text = error;
            _feedback.ForeColor = P.Red;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Enter) { Submit(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
