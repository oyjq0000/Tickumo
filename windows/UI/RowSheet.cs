using System;
using System.Drawing;
using System.Windows.Forms;

namespace ChinaClock
{
    // ============================ 行式设置面板 ============================

    // 设置窗右侧内容区和设置弹窗共用的一套行布局：左侧标题和可选帮助、右侧控件、
    // 底部 1px 分隔线（Win11 设置 / ElevenClock 的行式样）。行高、边距和控件工厂只在
    // 这里定义，弹窗和设置页才不会各自漂移。坐标按 96dpi 设计，经宿主的 Scale() 按 DPI 缩放。
    internal sealed class RowSheet
    {
        internal readonly Panel Content;
        private readonly int _width;
        internal int RowY;                  // 行游标：下一行的顶部
        internal int StatusIndent;          // 多行状态并列时共用的起始位置
        private readonly PanelPalette _p;
        private readonly Func<int, int> _scale;
        private readonly Action _apply;     // 控件改动后的即时保存；构建期由宿主自己拦下
        private readonly Font _fPage, _fTitle, _fDesc, _fCtl;

        internal RowSheet(Panel content, PanelPalette palette, Func<int, int> scale,
            Font page, Font title, Font desc, Font ctl, Action apply, int layoutWidth = 0)
        {
            Content = content;
            _width = Math.Max(content.Width, layoutWidth);
            _p = palette;
            _scale = scale;
            _apply = apply;
            _fPage = page;
            _fTitle = title;
            _fDesc = desc;
            _fCtl = ctl;
            content.AutoScroll = true;
            content.BackColor = palette.Back;
        }

        private int Scale(int v) { return _scale(v); }

        // 页标题：行从标题下方开始。
        internal void AddPageTitle(string text)
        {
            RowY = 0;
            AddSectionTitle(text);
        }

        // 分组标题：与页标题同款，弹窗里用它隔开几组行。
        internal void AddSectionTitle(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = _fPage;
            l.ForeColor = _p.Text;
            l.BackColor = _p.Back;
            l.AutoSize = true;
            l.Location = new Point(Scale(28), RowY + Scale(16));
            Content.Controls.Add(l);
            RowY += Scale(16) + Scale(36);
        }

        // 设置名称和帮助按钮共用一条中心线，问号有独立的点击区域。
        private Label AddTitle(string title, int center, int available, string help, bool danger, out int end)
        {
            int pad = Scale(28), height = Scale(24);
            var label = new Label {
                Text = title, Font = _fTitle, ForeColor = danger ? _p.Red : _p.Text, BackColor = _p.Back,
                AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft,
                Location = new Point(pad, center - height / 2)
            };
            int limit = available - (help == null ? 0 : height);
            label.Size = new Size(Math.Min(label.PreferredWidth + Scale(2), Math.Max(1, limit)), height);
            Content.Controls.Add(label);
            end = label.Right;
            if (help != null)
            {
                var button = new SettingsHelp(title, help, _fCtl, _p, Scale) { Location = new Point(end, label.Top) };
                Content.Controls.Add(button);
                end = button.Right;
            }
            return label;
        }

        // 简单选项只放一行。需要持续可见的配置、风险和异常使用独立的状态栏位。
        internal Label AddRow(string title, Control right, string help = null, string status = null, bool danger = false)
        {
            int padL = Scale(28), padR = Scale(24), rowH = Scale(52);
            int center = RowY + rowH / 2;
            if (string.IsNullOrEmpty(right.AccessibleName))
            {
                if (right is CheckBox || right is ComboBox) right.AccessibleName = title;
                else if (right is RoundButton) right.AccessibleName = title + " " + right.Text;
            }
            if (help != null && string.IsNullOrEmpty(right.AccessibleDescription)) right.AccessibleDescription = help;
            right.Font = _fCtl;
            right.BackColor = _p.Back;
            right.ForeColor = _p.Text;
            Size size = right is CheckBox ? right.GetPreferredSize(Size.Empty) : right.Size;
            right.Location = new Point(_width - padR - size.Width, center - size.Height / 2);
            int textRight = right.Left - Scale(12), end;
            Label label = AddTitle(title, center, textRight - padL, help, danger, out end);
            // 点击无文字复选框对应的标题也能切换，不包含帮助按钮。
            var check = right as CheckBox;
            if (check != null && check.Text.Length == 0)
            {
                label.Cursor = check.Enabled ? Cursors.Hand : Cursors.Default;
                check.EnabledChanged += delegate { label.Cursor = check.Enabled ? Cursors.Hand : Cursors.Default; };
                label.MouseClick += delegate(object sender, MouseEventArgs e)
                {
                    if (e.Button != MouseButtons.Left || !check.Enabled) return;
                    check.Focus();
                    check.Checked = !check.Checked;
                };
            }

            Label info = null;
            if (status != null)
            {
                int left = Math.Max(end + Scale(8), padL + StatusIndent);
                info = new Label {
                    Text = status, Font = _fDesc, ForeColor = _p.Sub, BackColor = _p.Back, UseMnemonic = false,
                    AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
                    Bounds = new Rectangle(left, center - Scale(19), Math.Max(1, textRight - left), Scale(38))
                };
                Content.Controls.Add(info);
            }
            Content.Controls.Add(right);
            AddSeparator(padL, padR, RowY + rowH);
            RowY += rowH;
            return info;
        }

        // 滑块和订阅列表独占下一行。
        internal void AddRowFull(string title, Control right, string help = null)
        {
            int padL = Scale(28), padR = Scale(24), width = _width - padL - padR, end;
            AddTitle(title, RowY + Scale(20), width, help, false, out end);
            right.Location = new Point(padL, RowY + Scale(36));
            right.Width = width;
            Content.Controls.Add(right);
            RowY += Scale(36) + right.Height + Scale(10);
            AddSeparator(padL, padR, RowY);
        }

        private void AddSeparator(int padL, int padR, int y)
        {
            Label sep = new Label();
            sep.BackColor = _p.Border;
            sep.Location = new Point(padL, y);
            sep.Size = new Size(_width - padL - padR, 1);
            Content.Controls.Add(sep);
        }

        // 尾部 8px 留白加窗体底部的 10px 圆角，保持原有的滚动余量。
        internal void AddTail()
        {
            Label tail = new Label();
            tail.Size = new Size(1, Scale(8));
            tail.Location = new Point(0, RowY);
            tail.BackColor = _p.Back;
            Content.Controls.Add(tail);
        }

        // ---------- 通用控件工厂（统一接入主题色 + 即时保存事件） ----------

        internal CheckBox NewCheck(bool val)
        {
            CheckBox cb = new CheckBox();
            cb.AutoSize = true;
            cb.Checked = val;
            cb.ForeColor = _p.Text;
            cb.BackColor = _p.Back;
            cb.Font = _fCtl;
            cb.CheckedChanged += delegate { _apply(); };
            return cb;
        }

        internal ComboBox NewCombo(int w, int selIdx, object[] items)
        {
            ComboBox c = new RoundComboBox
            {
                // 排版前固定最终字体，避免放入组合行后继承父控件字体导致下拉框变高。
                Font = _fCtl,
                FillColor = _p.BtnBg,
                BorderColor = _p.Border,
                TextColor = _p.Text,
                Accent = _p.Accent
            };
            c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.Size = new Size(w, Scale(24));
            foreach (object o in items) c.Items.Add(o);
            c.SelectedIndex = selIdx;
            c.SelectedIndexChanged += delegate { _apply(); };
            return c;
        }

        internal RadioButton NewRadio(string text, bool val)
        {
            RadioButton rb = new RadioButton();
            rb.Text = text;
            rb.AutoSize = true;
            rb.Checked = val;
            rb.ForeColor = _p.Text;
            rb.BackColor = _p.Back;
            rb.Font = _fCtl;
            rb.CheckedChanged += delegate { if (rb.Checked) _apply(); };
            return rb;
        }

        internal RoundButton NewButton(string text, int w, bool primary)
        {
            RoundButton b = new RoundButton();
            b.TabStop = true;
            b.Text = text;
            b.Size = new Size(w, Scale(30));
            b.Font = _fCtl;
            b.Primary = primary;
            b.Accent = _p.Accent;
            if (primary) b.TextC = Color.White;
            else { b.TextC = _p.Text; b.NeutralBg = _p.BtnBg; b.NeutralBorder = _p.Border; }
            return b;
        }

        internal Panel ButtonPair(RoundButton first, RoundButton second, int gap)
        {
            var group = new Panel { Height = Math.Max(first.Height, second.Height), BackColor = _p.Back };
            group.Controls.AddRange(new Control[] { first, second });
            group.Width = PlaceIn(group, second, PlaceIn(group, first, 0) + Scale(gap));
            return group;
        }

        // 排在一行右侧的几个控件：从左到右靠左排，垂直居中，返回右边界。
        internal int PlaceIn(Control row, Control control, int left)
        {
            Size size = control.AutoSize ? control.GetPreferredSize(Size.Empty) : control.Size;
            control.Bounds = new Rectangle(left, Math.Max(0, row.Height / 2 - size.Height / 2), size.Width, size.Height);
            return left + size.Width;
        }

        internal Label SideLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, UseMnemonic = false, Font = _fCtl, ForeColor = _p.Text, BackColor = _p.Back };
        }
    }
}
