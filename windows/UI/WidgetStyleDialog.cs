using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ChinaClock
{
    // 单个桌面组件的设置：内容、外观和交互都只作用于这一张卡，互不影响。
    internal sealed class WidgetStyleDialog : ThemedDialog
    {
        private const int DialogWidth = 380;
        private readonly WidgetKind _kind;
        private readonly WidgetStyle _value;
        private readonly CheckBox _pinned, _pass, _edge, _important, _titles;
        private readonly ComboBox _alpha, _size, _font, _radius, _view;
        private ComboBox _target; // 在 TargetRow 里赋值
        private readonly int[] _sizes = { 85, 100, 115, 130 }, _fonts = { 90, 100, 110 }, _radii = { 0, 8, 15, 24 };
        private readonly int[] _opacity;
        private readonly List<string> _targets = new List<string>();

        // 在弹窗里改过日程（倒数目标旁的「管理…」）后调用，调用方据此刷新组件数据。
        internal Action AgendaChanged { get; set; }

        internal WidgetStyleDialog(WidgetKind kind)
            : base(DesktopWidgetForm.Names[(int)kind] + " · 设置", DialogWidth,
                390 + (kind == WidgetKind.Month ? 88 : kind == WidgetKind.Countdown ? 92 : kind == WidgetKind.Today ? 44 : 0))
        {
            ShowInTaskbar = false;
            _kind = kind;
            _value = Settings.Widgets.Style((int)kind);
            _opacity = Enumerable.Range(0, 15).Select(i => 100 - i * 5).Concat(new[] { _value.Opacity })
                .Distinct().OrderByDescending(n => n).ToArray();
            var presets = new[] { "小   85%", "标准   100%", "大   115%", "特大   130%" };
            var manual = _value.ManualSize;
            if (!manual.IsEmpty)
                presets = presets.Concat(new[] { "自定义   " + manual.Width + " × " + manual.Height }).ToArray();
            int y = 56;
            if (kind == WidgetKind.Countdown)
            {
                _target = TargetRow(y);
                _important = Check(23, y + 48, "列表显示最近三个重要日", Settings.Widgets.ImportantList);
                y += 92;
            }
            if (kind == WidgetKind.Today)
            {
                // 只作用于这张卡的展开安排：关掉后显示时间和序号。
                _titles = Check(23, y, "显示日程标题", Settings.Widgets.TodayTitles);
                y += 44;
            }
            if (kind == WidgetKind.Month)
            {
                int view = Settings.Widgets.View;
                _view = Row(y, "视图", new[] { "月视图", "三日视图", "周视图" }, view == 7 ? 2 : view == 3 ? 1 : 0);
                y += 44;
                // 只作用于这张卡的日期悬停和三日、周视图。
                _titles = Check(23, y, "显示日程标题", Settings.Widgets.MonthTitles);
                y += 44;
            }
            Caption(y, "外观");
            y += 30;
            _size = Row(y, "组件大小", presets, manual.IsEmpty ? Array.IndexOf(_sizes, _value.Size) : _sizes.Length);
            _font = Row(y + 44, "文字大小", new[] { "小   90%", "标准   100%", "大   110%" },
                Array.IndexOf(_fonts, _value.Font));
            _radius = Row(y + 88, "卡片圆角", new[] { "直角", "小圆角", "标准", "大圆角" },
                Array.IndexOf(_radii, _value.Radius));
            y += 132;
            Caption(y, "交互");
            y += 30;
            _pinned = Check(23, y, "始终置顶", _value.Pinned);
            _edge = Check(136, y, "贴边隐藏", _value.AutoHide);
            _pass = Check(250, y, "鼠标穿透", _value.ClickThrough);
            var help = new SettingsHelp(_pass.Text, "鼠标点击会交给下方窗口。需要操作组件时，可在月历的「桌面组件」菜单中选择「临时查看」。", _fText, P, Scale);
            help.Location = new Point(_pass.Right, _pass.Top + (_pass.Height - help.Height) / 2);
            Controls.Add(help);
            y += 44;
            _alpha = Row(y, "不透明度", _opacity.Select(v => v + "%").ToArray(), Array.IndexOf(_opacity, _value.Opacity));
            y += 48;
            var reset = NewBtn("恢复默认", 90, false);
            reset.Location = new Point(Scale(23), Scale(y));
            reset.Click += delegate { Restore(); };
            var cancel = NewBtn("取消", 74, false);
            cancel.Location = new Point(Scale(193), Scale(y));
            cancel.Click += delegate { Close(); };
            var apply = NewBtn("应用", 82, true);
            apply.Location = new Point(Scale(275), Scale(y));
            apply.Click += delegate { Commit(); DialogResult = DialogResult.OK; };
            Controls.Add(reset);
            Controls.Add(cancel);
            Controls.Add(apply);
        }

        // 把弹窗里的选择写回这一张卡。交互不再区分「跟随默认」和「单独设置」，改了就只记在这张卡上。
        internal void Commit()
        {
            if (_size.SelectedIndex < _sizes.Length)
            {
                _value.Size = _sizes[_size.SelectedIndex];
                _value.ManualSize = Size.Empty;
            }
            _value.Font = _fonts[_font.SelectedIndex];
            _value.Radius = _radii[_radius.SelectedIndex];
            _value.Custom = true;
            _value.Pinned = _pinned.Checked;
            _value.AutoHide = _edge.Checked;
            _value.ClickThrough = _pass.Checked;
            _value.Opacity = _opacity[_alpha.SelectedIndex];
            Settings.Widgets.Styles[(int)_kind] = _value;
            var w = Settings.Widgets;
            if (_important != null) w.ImportantList = _important.Checked;
            if (_titles != null)
            {
                if (_kind == WidgetKind.Today) w.TodayTitles = _titles.Checked;
                else w.MonthTitles = _titles.Checked;
            }
            if (_target != null && _target.SelectedIndex >= 0 && w.Target != _targets[_target.SelectedIndex])
            {
                w.Previous = w.Target;
                w.Target = _targets[_target.SelectedIndex];
            }
            if (_view != null) w.View = _view.SelectedIndex == 2 ? 7 : _view.SelectedIndex == 1 ? 3 : 0;
            Settings.Save();
        }

        private void Restore()
        {
            _size.SelectedIndex = 1;
            _font.SelectedIndex = 1;
            _radius.SelectedIndex = 2;
            _pinned.Checked = _edge.Checked = _pass.Checked = false;
            _alpha.SelectedIndex = Array.IndexOf(_opacity, 100);
            if (_important != null) _important.Checked = false;
            if (_titles != null) _titles.Checked = false;
            if (_view != null) _view.SelectedIndex = 0;
            if (_target != null) _target.SelectedIndex = 0;
        }

        private void FillTargets()
        {
            string current = Settings.Widgets.Target;
            _targets.Clear();
            _targets.AddRange(new[] { "festival", "next" });
            var names = new List<string> { "下一个节日", "最近的倒数日" };
            foreach (var item in AgendaStore.Countdowns().OrderBy(a => a.Date))
            {
                _targets.Add(WidgetCountdown.Key(item));
                names.Add(item.Date.ToString("yyyy-MM-dd") + "  " + item.Text);
            }
            if (!_targets.Contains(current))
            {
                // 固定的日程被删掉后保留原记录，等用户重选。
                _targets.Add(current);
                var selected = WidgetCountdown.Resolve(MainClock.Now.Date, current);
                names.Add(selected == null ? "目标已移除，请重选" : "已固定　" + selected.Title);
            }
            _target.BeginUpdate();
            _target.Items.Clear();
            _target.Items.AddRange(names.ToArray());
            _target.SelectedIndex = _targets.IndexOf(current);
            _target.EndUpdate();
        }

        private ComboBox TargetRow(int y)
        {
            Controls.Add(new Label { Text = "倒数目标", Font = _fText, ForeColor = P.Text, AutoSize = true,
                Location = new Point(Scale(23), Scale(y + 4)) });
            var manage = NewBtn("管理", 52, false);
            manage.Location = new Point(Scale(100), Scale(y - 3));
            manage.Click += delegate
            {
                using (var manager = new AgendaManagerForm()) manager.ShowDialog(this);
                if (AgendaChanged != null) AgendaChanged();
                FillTargets();
            };
            Controls.Add(manage);
            _target = Row(y, "倒数日目标", new string[0], -1, false);
            _target.DropDownWidth = Scale(340);
            FillTargets();
            return _target;
        }

        private void Caption(int y, string text)
        {
            Controls.Add(new Label { Text = text, Font = _fSub, ForeColor = P.Sub, AutoSize = true,
                Location = new Point(Scale(23), Scale(y + 6)) });
        }

        private CheckBox Check(int x, int y, string title, bool value)
        {
            var box = new CheckBox { Text = title, AutoSize = true, Font = _fText, ForeColor = P.Text, Checked = value,
                Location = new Point(Scale(x), Scale(y)) };
            Controls.Add(box);
            return box;
        }

        // 左边标题、右边下拉框的一行；withLabel 为 false 时标题由调用方自己排（旁边还要放按钮）。
        private ComboBox Row(int y, string title, string[] items, int index, bool withLabel = true)
        {
            if (withLabel)
                Controls.Add(new Label { Text = title, Font = _fText, ForeColor = P.Text, AutoSize = true,
                    Location = new Point(Scale(23), Scale(y + 4)) });
            // 和设置页同款的圆角下拉框。
            var combo = new RoundComboBox { FillColor = P.BtnBg, BorderColor = P.Border, TextColor = P.Text, Accent = P.Accent,
                Font = _fText, AccessibleName = title, Location = new Point(Scale(190), Scale(y)), Width = Scale(167) };
            combo.Items.AddRange(items);
            combo.SelectedIndex = index;
            Controls.Add(combo);
            return combo;
        }
    }
}
