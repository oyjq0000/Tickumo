using System;
using System.Drawing;
using System.Windows.Forms;

namespace ChinaClock
{
    // ============================ 行式设置面板 ============================

    // 设置窗右侧内容区和设置弹窗共用的一套行布局：左侧标题加灰色说明、右侧控件、
    // 底部 1px 分隔线（Win11 设置 / ElevenClock 的行式样）。行高、边距和控件工厂只在
    // 这里定义，弹窗和设置页才不会各自漂移。坐标按 96dpi 设计，经宿主的 Scale() 按 DPI 缩放。
    internal sealed class RowSheet
    {
        internal readonly Panel Content;
        internal int RowY;                  // 行游标：下一行的顶部
        private readonly PanelPalette _p;
        private readonly Func<int, int> _scale;
        private readonly Action _apply;     // 控件改动后的即时保存；构建期由宿主自己拦下
        private readonly Font _fPage, _fTitle, _fDesc, _fCtl;

        internal RowSheet(Panel content, PanelPalette palette, Func<int, int> scale,
            Font page, Font title, Font desc, Font ctl, Action apply)
        {
            Content = content;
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

        // 一行：左侧标题(+灰色说明)，右侧控件，底部 1px 分隔线。
        // 返回说明 Label（无说明时返回 null）——「立即更新」行的动态状态文本用。
        // 带说明的行高 56：设置窗一屏正好放下七行，不用滚动。
        internal Label AddRow(string title, string desc, Control right, bool danger)
        {
            int padL = Scale(28), padR = Scale(24);
            int rowH = desc != null ? Scale(56) : Scale(44);
            int rightWidth = right == null ? 0 : right is CheckBox ? right.GetPreferredSize(Size.Empty).Width : right.Width;
            int textWidth = Math.Max(Scale(60), Content.Width - padL - padR - rightWidth - (right == null ? 0 : Scale(16)));

            Label t = new Label();
            t.Text = title;
            t.Font = _fTitle;
            t.ForeColor = danger ? _p.Red : _p.Text;
            t.BackColor = _p.Back;
            t.AutoSize = false;
            t.AutoEllipsis = true;
            t.Size = new Size(textWidth, Scale(20));
            t.Location = new Point(padL, RowY + (desc != null ? Scale(9) : Scale(13)));
            Content.Controls.Add(t);

            Label descLabel = null;
            if (desc != null)
            {
                descLabel = new Label();
                descLabel.Text = desc;
                descLabel.Font = _fDesc;
                descLabel.ForeColor = _p.Sub;
                descLabel.BackColor = _p.Back;
                descLabel.AutoSize = false;
                descLabel.AutoEllipsis = true;
                descLabel.Size = new Size(textWidth, Scale(18));
                descLabel.Location = new Point(padL, RowY + Scale(31));
                Content.Controls.Add(descLabel);
            }

            if (right != null)
            {
                right.Font = _fCtl;
                right.BackColor = _p.Back;
                right.ForeColor = _p.Text;
                right.Location = new Point(Content.Width - padR - rightWidth, RowY + (rowH - right.Height) / 2);
                Content.Controls.Add(right);
                right.BringToFront(); // WinForms 后加的 z 序在底：说明 Label 若过长延伸到按钮 x 区会盖住按钮（MCP 行实测），右侧控件一律提到最上层
            }

            AddSeparator(padL, padR, RowY + rowH);
            RowY += rowH;
            return descLabel;
        }

        // 全宽输入行：标题+说明在上，控件整行铺在下（Win11 文本输入行式样，避免长说明与右对齐控件相撞）
        internal void AddRowFull(string title, string desc, Control right)
        {
            int padL = Scale(28), padR = Scale(24);
            int controlTop = Scale(desc == null ? 34 : 50);
            int rowH = Math.Max(Scale(88), controlTop + right.Height + Scale(8));

            Label t = new Label();
            t.Text = title;
            t.Font = _fTitle;
            t.ForeColor = _p.Text;
            t.BackColor = _p.Back;
            t.AutoSize = true;
            t.Location = new Point(padL, RowY + Scale(9));
            Content.Controls.Add(t);

            if (desc != null)
            {
                Label d = new Label();
                d.Text = desc;
                d.Font = _fDesc;
                d.ForeColor = _p.Sub;
                d.BackColor = _p.Back;
                d.AutoSize = true;
                d.Location = new Point(padL, RowY + Scale(31));
                Content.Controls.Add(d);
            }

            right.Location = new Point(padL, RowY + controlTop);
            right.Width = Content.Width - padL - padR;
            Content.Controls.Add(right);

            AddSeparator(padL, padR, RowY + rowH);
            RowY += rowH;
        }

        private void AddSeparator(int padL, int padR, int y)
        {
            Label sep = new Label();
            sep.BackColor = _p.Border;
            sep.Location = new Point(padL, y);
            sep.Size = new Size(Content.Width - padL - padR, 1);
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
            rb.CheckedChanged += delegate { _apply(); };
            return rb;
        }

        internal RoundButton NewButton(string text, int w, bool primary)
        {
            RoundButton b = new RoundButton();
            b.Text = text;
            b.Size = new Size(w, Scale(30));
            b.Font = _fCtl;
            b.Primary = primary;
            b.Accent = _p.Accent;
            if (primary) b.TextC = Color.White;
            else { b.TextC = _p.Text; b.NeutralBg = _p.BtnBg; b.NeutralBorder = _p.Border; }
            return b;
        }

        // 排在一行右侧的几个控件：从左到右靠左排，垂直居中，返回右边界。
        internal int PlaceIn(Control row, Control control, int left)
        {
            Size size = control.AutoSize ? control.GetPreferredSize(Size.Empty) : control.Size;
            control.Bounds = new Rectangle(left, Math.Max(0, (row.Height - size.Height) / 2), size.Width, size.Height);
            return left + size.Width;
        }

        internal Label SideLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, UseMnemonic = false, Font = _fCtl, ForeColor = _p.Text, BackColor = _p.Back };
        }
    }
}
