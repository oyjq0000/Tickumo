using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ChinaClock
{
    // 配置中的 0 表示自动字号、自动宽度或居中。自动时显示排版实测值，
    // 只有用户修改才切换到手动，预览刷新和输入中间态均不写回配置。
    internal sealed class ClockPixelEditor : Panel
    {
        private readonly PanelPalette _palette;
        private readonly Func<int, int> _scale;
        private readonly int _min, _max, _step;
        private readonly TextBox _input;
        private readonly RoundButton _minus, _plus, _reset;
        private int _value, _automatic;
        private bool _editing, _modified, _writing;
        internal event Action ValueChanged;

        internal ClockPixelEditor(PanelPalette palette, Func<int, int> scale, Font font, Font symbols, string title,
            int value, int min, int max, int step)
        {
            _palette = palette;
            _scale = scale;
            _min = min;
            _max = max;
            _step = step;
            _value = value;
            DoubleBuffered = true;
            Font = font;
            BackColor = palette.Back;
            AccessibleName = title;
            Size = new Size(scale(340), scale(30));

            _minus = Button("−", "减小" + title, 2, 34, delegate { Adjust(-1); });
            _input = new TextBox {
                Font = font, BorderStyle = BorderStyle.None, BackColor = palette.FieldBg,
                TextAlign = HorizontalAlignment.Center, AccessibleName = title + "（像素）",
                AccessibleDescription = min + " 至 " + max + "，方向键微调，回车确认，Esc 撤销输入。",
                Left = scale(42), Width = scale(160), MaxLength = 12
            };
            Controls.Add(_input);
            _input.Top = (Height - _input.Height) / 2;
            _input.Enter += delegate { _editing = true; RefreshText(); _input.SelectAll(); Invalidate(); };
            _input.TextChanged += delegate { if (!_writing) _modified = true; };
            _input.Leave += delegate { _editing = false; Commit(); Invalidate(); };
            _plus = Button("+", "增大" + title, 208, 34, delegate { Adjust(1); });
            _minus.BackColor = _plus.BackColor = palette.FieldBg;
            _minus.Font = _plus.Font = symbols;
            _reset = Button("", title + (_min < 0 ? "恢复居中" : "恢复自动"), 256, 84, delegate { Value = 0; });
            _reset.Bounds = new Rectangle(scale(256), 0, Width - scale(256), Height);
            RefreshText();
        }

        private RoundButton Button(string caption, string name, int x, int width, Action click)
        {
            var button = new RoundButton {
                Text = caption, AccessibleName = name, TabStop = true, Font = Font,
                NeutralBg = _palette.FieldBg, NeutralBorder = _palette.FieldBg, TextC = _palette.Text,
                Bounds = new Rectangle(_scale(x), _scale(2), _scale(width), Height - 2 * _scale(2))
            };
            button.Click += delegate { click(); };
            Controls.Add(button);
            return button;
        }

        internal int Value
        {
            get { return _value; }
            set
            {
                bool changed = _value != value;
                _value = value;
                _modified = false;
                RefreshText();
                if (changed && ValueChanged != null) ValueChanged();
            }
        }

        private int Displayed { get { return Value == 0 ? _automatic : Value; } }

        internal void ShowAutomatic(int pixels)
        {
            if (pixels == _automatic) return;
            _automatic = pixels;
            if (Value == 0 && !_editing) RefreshText();
        }

        private void RefreshText()
        {
            _writing = true;
            int pixels = Displayed;
            _input.ForeColor = Value == 0 && !_editing ? _palette.Sub : _palette.Text;
            // 尚未排版时没有可展示的实测值。水平偏移为 0 则确实表示居中。
            if (pixels == 0 && _min > 0) _input.Text = _editing ? "" : "—";
            else _input.Text = _editing ? pixels.ToString() : (_min < 0 && pixels > 0 ? "+" : "") + pixels + " px";
            _writing = false;
            _minus.Enabled = pixels > _min;
            _plus.Enabled = pixels < _max;
            string mode = _min < 0 ? "居中" : "自动";
            _reset.Text = (Value == 0 ? "✓ " : "") + mode;
            _reset.AccessibleDescription = Value == 0 ? "当前" + mode : "当前手动设置";
            _reset.NeutralBg = Value == 0 ? _palette.ChoiceBg : _palette.Back;
            _reset.NeutralBorder = Value == 0 ? _palette.ChoiceBg : _palette.FieldBorder;
            _reset.TextC = Value == 0 ? PanelPalette.Blend(_palette.Text, _palette.Accent, .48f) : _palette.Text;
            _reset.Invalidate();
        }

        internal void Commit()
        {
            int parsed;
            string input = _input.Text.Trim();
            if (input.EndsWith("px", StringComparison.OrdinalIgnoreCase)) input = input.Substring(0, input.Length - 2);
            Value = _modified && int.TryParse(input, out parsed) ? Math.Max(_min, Math.Min(_max, parsed)) : _value;
        }

        private void Adjust(int direction)
        {
            if (_modified) Commit();
            Value = Math.Max(_min, Math.Min(_max, Displayed + direction * _step));
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_input.Focused)
            {
                if (keyData == Keys.Enter) Commit();
                else if (keyData == Keys.Escape && _modified) Value = _value;
                else if (keyData == Keys.Up || keyData == Keys.Down) Adjust(keyData == Keys.Up ? 1 : -1);
                else if (keyData == Keys.PageUp || keyData == Keys.PageDown) Adjust(keyData == Keys.PageUp ? 5 : -5);
                else return base.ProcessCmdKey(ref msg, keyData);
                _input.SelectAll();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new Rectangle(0, 0, _scale(244), Height);
            using (var path = UiDraw.RoundedPath(box, _scale(6)))
            using (var fill = new SolidBrush(_palette.FieldBg))
            using (var edge = new Pen(_editing ? _palette.Accent : _palette.FieldBorder))
            using (var divider = new Pen(_palette.FieldBorder))
            {
                g.FillPath(fill, path);
                g.DrawPath(edge, path);
                foreach (int x in new[] { _scale(38), _scale(206) })
                    g.DrawLine(divider, x, _scale(6), x, Height - _scale(6));
            }
        }
    }
}
