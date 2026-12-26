using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed partial class SettingsForm
    {
        private readonly CheckBox[] _widgetChecks = new CheckBox[3];
        private readonly RoundButton[] _widgetAdjust = new RoundButton[3];
        private CheckBox _showTitles;
        private ComboBox _peekKey, _quickKey;
        private Label _keyStatus;
        private RoundButton _widgetReset;
        private ToolTip _widgetTips;
        private static readonly string[] KeysAvailable = new[] { "" }.Concat(
            "KNABDEFGHIJLMOPQRSTUVWXYZ".Select(c => c.ToString())).ToArray();

        private ComboBox WidgetShortcut(string name, string key)
        {
            var combo = NewCombo(Scale(120), Array.IndexOf(KeysAvailable, key),
                KeysAvailable.Select(k => k == "" ? "关闭" : "Ctrl + Alt + " + k).ToArray());
            combo.AccessibleName = name;
            return combo;
        }

        // 排在一行右侧的几个控件：从左到右靠左排，垂直居中，返回右边界。
        private static int PlaceIn(Panel row, Control control, int left)
        {
            Size size = control.AutoSize ? control.GetPreferredSize(Size.Empty) : control.Size;
            control.Bounds = new Rectangle(left, Math.Max(0, (row.Height - size.Height) / 2), size.Width, size.Height);
            return left + size.Width;
        }

        private Label SideLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, UseMnemonic = false, Font = _fCtl, ForeColor = P.Text, BackColor = P.Back };
        }

        private ToolTip WidgetTips
        {
            get
            {
                if (_widgetTips == null)
                {
                    _widgetTips = new ToolTip { ShowAlways = true, InitialDelay = 400 };
                    Disposed += delegate { _widgetTips.Dispose(); };
                }
                return _widgetTips;
            }
        }

        // ---------- 页 7 桌面组件：每个组件一行「调整… + 显示开关」，它自己的设置在弹窗里 ----------

        private void BuildWidgets()
        {
            var w = Settings.Widgets;
            AddPageTitle("桌面组件");
            string[] titles = { "今日小卡", "倒数日", "常驻月历" };
            string[] notes = { "显示今明两天接下来的安排", "显示节日、生日和纪念日的倒数", "贴在桌面的月历，悬停看日程" };
            for (int i = 0; i < titles.Length; i++)
            {
                var kind = (WidgetKind)i;
                var adjust = _widgetAdjust[i] = NewButton("调整", Scale(64), false);
                adjust.AccessibleName = "调整" + titles[i];
                adjust.Click += delegate
                {
                    using (var dialog = new WidgetStyleDialog(kind))
                    {
                        dialog.AgendaChanged = delegate { if (_clock != null) _clock.UpdateWidgetData(); };
                        if (dialog.ShowDialog(this) == DialogResult.OK && _clock != null) _clock.SyncWidgets();
                    }
                };
                // 勾选框带上“在桌面显示”几个字，才看得出它是显示开关。
                var cb = _widgetChecks[i] = NewCheck(w.Enabled[i]);
                cb.Text = "在桌面显示";
                cb.AccessibleName = "在桌面显示" + titles[i];
                var row = new Panel { Height = Scale(32), BackColor = P.Back };
                row.Controls.Add(adjust);
                row.Controls.Add(cb);
                row.Width = PlaceIn(row, adjust, PlaceIn(row, cb, 0) + Scale(18));
                AddRow(titles[i], notes[i], row, false);
            }

            // 以下三项为三个组件共用或不属于任何单个组件，留在页面上。
            _showTitles = NewCheck(w.Titles);
            _showTitles.AccessibleName = "显示日程标题";
            AddRow("显示日程标题", "今日展开、日期悬停和三日、周视图里显示标题", _showTitles, false);

            _peekKey = WidgetShortcut("临时查看组件", w.PeekKey);
            _quickKey = WidgetShortcut("快捷新建日程", w.QuickKey);
            Label peekLabel = SideLabel("临时查看"), quickLabel = SideLabel("快捷新建");
            var keys = new Panel { Height = Scale(32), BackColor = P.Back };
            keys.Controls.Add(peekLabel);
            keys.Controls.Add(_peekKey);
            keys.Controls.Add(quickLabel);
            keys.Controls.Add(_quickKey);
            int x = PlaceIn(keys, peekLabel, 0);
            x = PlaceIn(keys, _peekKey, x + Scale(6)) + Scale(12);
            x = PlaceIn(keys, quickLabel, x);
            keys.Width = PlaceIn(keys, _quickKey, x + Scale(6));
            _keyStatus = AddRow("快捷键", "", keys, false);
            WidgetTips.SetToolTip(_peekKey, "把组件临时提到最前面并暂停穿透，再按一次或按 Esc 收起");
            WidgetTips.SetToolTip(_quickKey, "直接打开日程编辑器，按 Ctrl+Enter 保存；不依赖组件");

            _widgetReset = NewButton("恢复位置", Scale(96), false);
            _widgetReset.Click += delegate
            {
                Array.Clear(Settings.Widgets.Locations, 0, 3);
                Array.Clear(Settings.Widgets.Devices, 0, 3);
                Settings.Widgets.Column = "012";
                ApplyWidgets();
            };
            AddRow("组件位置", "恢复默认排列，清除贴边状态", _widgetReset, false);
            UpdateWidgetState();
        }

        // 一个组件都没开时，只对组件生效的选项置灰。
        private void UpdateWidgetState()
        {
            bool any = Settings.Widgets.Any;
            _showTitles.Enabled = _peekKey.Enabled = any;
            _widgetReset.Enabled = any;
            _widgetReset.TextC = any ? P.Text : P.Sub; // 按钮是自绘的，置灰要自己给颜色
            ShowKeyStatus();
        }

        // 说明区只有九个汉字宽，这行右侧排了两个下拉框，提示要短。
        private void ShowKeyStatus()
        {
            string text;
            if (_clock != null && _clock.PeekUnavailable) text = "临时查看键已被占用";
            else if (_clock != null && _clock.QuickUnavailable) text = "快捷新建键已被占用";
            else if (!Settings.Widgets.Any && Settings.Widgets.PeekKey != "") text = "启用组件后生效";
            else text = "";
            _keyStatus.Text = text;
            _keyStatus.ForeColor = text.EndsWith("被占用", StringComparison.Ordinal) ? P.Red : P.Sub;
        }

        private void ApplyWidgets()
        {
            var w = Settings.Widgets;
            if (_peekKey.SelectedIndex < 0 || _quickKey.SelectedIndex < 0) return;
            string peek = KeysAvailable[_peekKey.SelectedIndex], quick = KeysAvailable[_quickKey.SelectedIndex];
            if (peek != "" && peek == quick)
            {
                _building = true;
                try
                {
                    _peekKey.SelectedIndex = Array.IndexOf(KeysAvailable, w.PeekKey);
                    _quickKey.SelectedIndex = Array.IndexOf(KeysAvailable, w.QuickKey);
                }
                finally { _building = false; }
                _keyStatus.Text = "两个快捷键不能相同";
                _keyStatus.ForeColor = P.Red;
                return;
            }
            w.PeekKey = peek;
            w.QuickKey = quick;
            for (int i = 0; i < 3; i++) w.Enabled[i] = _widgetChecks[i].Checked;
            w.Titles = _showTitles.Checked;
            Settings.Save();
            if (_clock != null && !_clock.IsDisposed) _clock.SyncWidgets();
            UpdateWidgetState();
        }

        internal void OpenSettingsPage(int page)
        {
            CommitCalendarFont();
            _page = page;
            BuildPage();
            _nav.Invalidate();
        }

        internal void RefreshWidgetSettings()
        {
            if (_page == 7 && Enabled) BuildPage();
        }
    }
}
