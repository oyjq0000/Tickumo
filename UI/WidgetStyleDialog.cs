using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed class WidgetStyleDialog : ThemedDialog
    {
        private readonly WidgetStyle _value;
        private readonly CheckBox _custom, _pinned, _pass, _edge;
        private readonly ComboBox _alpha, _size, _font, _radius;
        private readonly int[] _sizes = { 85, 100, 115, 130 }, _fonts = { 90, 100, 110 }, _radii = { 0, 8, 15, 24 };
        private readonly int[] _opacity;

        internal WidgetStyleDialog(WidgetKind kind) : base(DesktopWidgetForm.Names[(int)kind] + " · 外观与交互", 380, 410)
        {
            ShowInTaskbar = false;
            _value = Settings.Widgets.Style((int)kind);
            _opacity = Enumerable.Range(0, 15).Select(i => 100 - i * 5).Concat(new[] { _value.Opacity })
                .Distinct().OrderByDescending(n => n).ToArray();
            var presets = new[] { "小   85%", "标准   100%", "大   115%", "特大   130%" };
            var manual = _value.ManualSize;
            if (!manual.IsEmpty)
                presets = presets.Concat(new[] { "自定义   " + manual.Width + " × " + manual.Height }).ToArray();
            _size = Row(60, "组件大小", presets, manual.IsEmpty ? Array.IndexOf(_sizes, _value.Size) : _sizes.Length);
            _font = Row(104, "文字大小", new[] { "小   90%", "标准   100%", "大   110%" },
                Array.IndexOf(_fonts, _value.Font));
            _radius = Row(148, "卡片圆角", new[] { "直角", "小圆角", "标准", "大圆角" },
                Array.IndexOf(_radii, _value.Radius));
            _custom = Check(23, 202, "独立设置交互与透明度", _value.Custom);
            _pinned = Check(23, 245, "始终置顶", _value.Pinned);
            _edge = Check(136, 245, "贴边隐藏", _value.AutoHide);
            _pass = Check(250, 245, "鼠标穿透", _value.ClickThrough);
            _alpha = Row(295, "不透明度", _opacity.Select(v => v + "%").ToArray(), Array.IndexOf(_opacity, _value.Opacity));
            _custom.CheckedChanged += delegate { EnableOverrides(); };
            EnableOverrides();
            var reset = NewBtn("恢复默认", 90, false);
            reset.Location = new Point(Scale(23), Scale(353));
            reset.Click += delegate { _size.SelectedIndex = 1; _font.SelectedIndex = 1; _radius.SelectedIndex = 2; _custom.Checked = false; };
            Controls.Add(reset);
            var cancel = NewBtn("取消", 74, false);
            cancel.Location = new Point(Scale(193), Scale(353));
            cancel.Click += delegate { Close(); };
            Controls.Add(cancel);
            var apply = NewBtn("应用", 82, true);
            apply.Location = new Point(Scale(275), Scale(353));
            apply.Click += delegate
            {
                if (_size.SelectedIndex < _sizes.Length)
                {
                    _value.Size = _sizes[_size.SelectedIndex];
                    _value.ManualSize = Size.Empty;
                }
                _value.Font = _fonts[_font.SelectedIndex];
                _value.Radius = _radii[_radius.SelectedIndex];
                _value.Custom = _custom.Checked;
                _value.Pinned = _pinned.Checked;
                _value.AutoHide = _edge.Checked;
                _value.ClickThrough = _pass.Checked;
                _value.Opacity = _opacity[_alpha.SelectedIndex];
                Settings.Widgets.Styles[(int)kind] = _value;
                Settings.Save();
                DialogResult = DialogResult.OK;
            };
            Controls.Add(apply);
        }

        private void EnableOverrides()
        {
            _alpha.Enabled = _pinned.Enabled = _pass.Enabled = _edge.Enabled = _custom.Checked;
        }

        private CheckBox Check(int x, int y, string title, bool value)
        {
            var box = new CheckBox { Text = title, AutoSize = true, Font = _fText, ForeColor = P.Text, Checked = value,
                Location = new Point(Scale(x), Scale(y)) };
            Controls.Add(box);
            return box;
        }

        private ComboBox Row(int y, string title, string[] items, int index)
        {
            Controls.Add(new Label { Text = title, Font = _fText, ForeColor = P.Text, AutoSize = true,
                Location = new Point(Scale(23), Scale(y + 4)) });
            var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
                BackColor = P.BtnBg, ForeColor = P.Text, Font = _fText, AccessibleName = title,
                Location = new Point(Scale(190), Scale(y)), Width = Scale(167) };
            combo.Items.AddRange(items);
            combo.SelectedIndex = index;
            Controls.Add(combo);
            return combo;
        }
    }
}
