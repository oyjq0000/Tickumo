using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed partial class SettingsForm
    {
        private readonly CheckBox[] _widgetChecks = new CheckBox[3];
        private CheckBox _widgetPin, _widgetAutoHide, _widgetPass, _showTitles, _important;
        private ComboBox _calendarView;
        private ComboBox _widgetOpacity, _widgetTarget, _peekKey, _quickKey;
        private Label _peekStatus, _quickStatus;
        private readonly List<string> _widgetTargets = new List<string>();
        private readonly List<int> _opacityValues = new List<int>();
        private static readonly string[] KeysAvailable = new[] { "" }.Concat(
            "KNABDEFGHIJLMOPQRSTUVWXYZ".Select(c => c.ToString())).ToArray();

        private ComboBox WidgetShortcut(string name, string key)
        {
            var combo = NewCombo(Scale(156), Array.IndexOf(KeysAvailable, key),
                KeysAvailable.Select(k => k == "" ? "关闭" : "Ctrl + Alt + " + k).ToArray());
            combo.AccessibleName = name;
            return combo;
        }

        private void BuildWidgets()
        {
            var w = Settings.Widgets;
            AddPageTitle("桌面组件");
            string[] titles = { "今日小卡", "倒数日", "常驻月历" };
            string[] notes = { "展开看安排，拉高可显示更多", "可在日程上右键，直接固定到桌面", "悬停预览日程，右键按日期新建" };
            for (int i = 0; i < titles.Length; i++)
            {
                CheckBox cb = _widgetChecks[i] = NewCheck(w.Enabled[i]);
                cb.AccessibleName = titles[i];
                AddRow(titles[i], notes[i], cb, false);
            }

            var group = new Panel { Width = Scale(251), Height = Scale(32) };
            for (int i = 0; i < 3; i++)
            {
                var kind = (WidgetKind)i;
                var button = NewButton(new[] { "今日", "倒数日", "月历" }[i], Scale(79), false);
                button.Left = Scale(86 * i);
                button.Click += delegate
                {
                    using (var dialog = new WidgetStyleDialog(kind))
                        if (dialog.ShowDialog(this) == DialogResult.OK && _clock != null) _clock.SyncWidgets();
                };
                group.Controls.Add(button);
            }
            AddRow("单卡设置", "拖动卡片边框调大小，也可选预设", group, false);
            _calendarView = NewCombo(Scale(146), w.View == 7 ? 2 : w.View == 3 ? 1 : 0, new[] { "月视图", "三日视图", "周视图" });
            AddRow("日历视图", "大号月视图同时显示农历与节气", _calendarView, false);
            _important = NewCheck(w.ImportantList);
            AddRow("最近三个重要日", "展示倒数日、生日和纪念日标题", _important, false);
            _showTitles = NewCheck(w.Titles);
            AddRow("显示日程标题", "用于今日展开、日期预览及三日和周视图", _showTitles, false);

            _widgetTargets.Clear();
            _widgetTargets.AddRange(new[] { "festival", "next" });
            var names = new List<string> { "下一个节日", "最近的倒数日" };
            foreach (var item in AgendaStore.Countdowns().OrderBy(a => a.Date))
            {
                _widgetTargets.Add(WidgetCountdown.Key(item));
                names.Add(item.Date.ToString("yyyy-MM-dd") + "  " + item.Text);
            }
            if (!_widgetTargets.Contains(w.Target))
            {
                _widgetTargets.Add(w.Target);
                var selected = WidgetCountdown.Resolve(MainClock.Now.Date, w.Target);
                names.Add(selected == null ? "目标已移除，请重选" : "已固定　" + selected.Title);
            }
            _widgetTarget = NewCombo(Scale(240), _widgetTargets.IndexOf(w.Target), names.ToArray());
            _widgetTarget.DropDownWidth = Scale(340);
            _widgetTarget.AccessibleName = "倒数日目标";
            AddRow("倒数日目标", "选择后，标题会显示在桌面上", _widgetTarget, false);
            var manage = NewButton("管理…", Scale(104), false);
            manage.Click += delegate
            {
                using (var manager = new AgendaManagerForm()) manager.ShowDialog(this);
                if (_clock != null) _clock.UpdateWidgetData();
                BuildPage();
            };
            AddRow("自定义倒数日", "右键任意日程，可直接在桌面倒数", manage, false);

            _peekKey = WidgetShortcut("临时查看组件", w.PeekKey);
            _peekStatus = AddRow("临时查看组件", "", _peekKey, false);
            _quickKey = WidgetShortcut("快捷新建日程", w.QuickKey);
            _quickStatus = AddRow("快捷新建日程", "", _quickKey, false);

            _widgetPin = NewCheck(w.Pinned);
            _widgetAutoHide = NewCheck(w.AutoHide);
            _widgetPass = NewCheck(w.ClickThrough);
            _widgetPin.AccessibleName = "始终置顶";
            _widgetAutoHide.AccessibleName = "贴边隐藏";
            _widgetPass.AccessibleName = "鼠标穿透";
            AddRow("始终置顶", "显示在普通窗口上方，全屏时自动避让", _widgetPin, false);
            _opacityValues.Clear();
            for (int v = 100; v >= 30; v -= 5) _opacityValues.Add(v);
            if (!_opacityValues.Contains(w.Opacity)) _opacityValues.Add(w.Opacity);
            _widgetOpacity = NewCombo(Scale(104), _opacityValues.IndexOf(w.Opacity),
                _opacityValues.Select(v => v + "%").ToArray());
            _widgetOpacity.AccessibleName = "组件不透明度";
            AddRow("不透明度", "仅影响这三种日历组件", _widgetOpacity, false);
            AddRow("贴边隐藏", "拖到屏幕左侧或右侧收起，移到边缘展开", _widgetAutoHide, false);
            AddRow("鼠标穿透", "点击交给下层窗口，临时查看时可拖动", _widgetPass, false);
            var reset = NewButton("恢复位置", Scale(104), false);
            reset.Click += delegate
            {
                Array.Clear(Settings.Widgets.Locations, 0, 3);
                Array.Clear(Settings.Widgets.Devices, 0, 3);
                Settings.Widgets.Column = "012";
                ApplyWidgets();
            };
            AddRow("组件位置", "恢复默认排列，清除贴边状态", reset, false);
            ShowKeyStatus();
        }

        private void ShowKeyStatus()
        {
            _peekStatus.Text = _clock != null && _clock.PeekUnavailable ? "快捷键已占用，请换一个组合" :
                !Settings.Widgets.Any ? "启用任一组件后生效" : "再次按下或按 Esc 收起临时预览";
            _quickStatus.Text = _clock != null && _clock.QuickUnavailable ? "快捷键已占用，请换一个组合" : "直接打开日程编辑器，Ctrl+Enter 保存";
        }

        private void ApplyWidgets()
        {
            var w = Settings.Widgets;
            if (_peekKey.SelectedIndex < 0 || _quickKey.SelectedIndex < 0 ||
                _widgetTarget.SelectedIndex < 0 || _widgetOpacity.SelectedIndex < 0) return;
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
                _quickStatus.Text = "两个快捷键不能相同，请重新选择";
                return;
            }
            w.PeekKey = peek;
            w.QuickKey = quick;
            for (int i = 0; i < 3; i++) w.Enabled[i] = _widgetChecks[i].Checked;
            w.Pinned = _widgetPin.Checked;
            w.AutoHide = _widgetAutoHide.Checked;
            w.ClickThrough = _widgetPass.Checked;
            w.Opacity = _opacityValues[_widgetOpacity.SelectedIndex];
            w.Titles = _showTitles.Checked;
            w.View = _calendarView.SelectedIndex == 2 ? 7 : _calendarView.SelectedIndex == 1 ? 3 : 0;
            w.ImportantList = _important.Checked;
            string target = _widgetTargets[_widgetTarget.SelectedIndex];
            if (w.Target != target)
            {
                w.Previous = w.Target;
                w.Target = target;
            }
            Settings.Save();
            if (_clock != null && !_clock.IsDisposed) _clock.SyncWidgets();
            ShowKeyStatus();
        }

        internal void OpenSettingsPage(int page)
        {
            FlushText();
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
