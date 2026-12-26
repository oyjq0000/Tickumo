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
        private CheckBox _widgetPin, _widgetAutoHide, _widgetPass, _showTitles, _important;
        private ComboBox _calendarView;
        private ComboBox _widgetOpacity, _widgetTarget, _peekKey, _quickKey;
        private Label _keyStatus;
        private RoundButton _widgetReset;
        private ToolTip _widgetTips;
        private readonly List<string> _widgetTargets = new List<string>();
        private readonly List<int> _opacityValues = new List<int>();
        // 每个组件自己的设置行：没启用时整组收起，下面的行上移。
        private readonly List<Control>[] _widgetGroups = { new List<Control>(), new List<Control>(), new List<Control>() };
        private readonly Label[] _widgetHeadSep = new Label[3];
        private readonly int[] _widgetGroupTop = new int[3], _widgetGroupHeight = new int[3];
        private Dictionary<Control, int> _widgetBaseTop;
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

        // 内容面板里新加的控件。右侧控件会被提到最上层，z 序和加入顺序不一致，不能按下标截取。
        private List<Control> AddedSince(HashSet<Control> before)
        {
            var added = new List<Control>();
            foreach (Control c in _content.Controls) if (!before.Contains(c)) added.Add(c);
            return added;
        }

        // 合并成一行的选项，各自的说明放在悬停提示里。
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

        // ---------- 页 7 桌面组件：三个组件各一块，勾选后才展开它自己的设置，最后是通用设置 ----------

        private void BuildWidgets()
        {
            var w = Settings.Widgets;
            AddPageTitle("桌面组件");
            string[] titles = { "今日小卡", "倒数日", "常驻月历" };
            string[] notes = { "显示今明两天接下来的安排", "显示节日、生日和纪念日的倒数", "贴在桌面的月历，悬停看日程" };
            for (int i = 0; i < titles.Length; i++)
            {
                var before = new HashSet<Control>(_content.Controls.Cast<Control>());
                CheckBox cb = _widgetChecks[i] = NewCheck(w.Enabled[i]);
                cb.AccessibleName = titles[i];
                AddRow(titles[i], notes[i], cb, false);
                _widgetHeadSep[i] = (Label)AddedSince(before).First(c => c.Height <= 1);
                // 这个组件的设置行缩进排在开关下面，只记下控件，显示与否见 UpdateWidgetRows。
                _widgetGroups[i].Clear();
                _widgetGroupTop[i] = _rowY;
                before = new HashSet<Control>(_content.Controls.Cast<Control>());
                _rowIndent = Scale(18);
                if (i == 0) AddWidgetStyleRow(WidgetKind.Today);
                else if (i == 1) BuildCountdownRows(w);
                else BuildMonthRows(w);
                _rowIndent = 0;
                _widgetGroups[i].AddRange(AddedSince(before));
                _widgetGroupHeight[i] = _rowY - _widgetGroupTop[i];
            }

            AddSectionTitle("通用");

            _showTitles = NewCheck(w.Titles);
            _showTitles.Text = "显示日程标题";
            _showTitles.AccessibleName = "显示日程标题";
            _opacityValues.Clear();
            for (int v = 100; v >= 30; v -= 5) _opacityValues.Add(v);
            if (!_opacityValues.Contains(w.Opacity)) _opacityValues.Add(w.Opacity);
            _widgetOpacity = NewCombo(Scale(80), _opacityValues.IndexOf(w.Opacity),
                _opacityValues.Select(v => v + "%").ToArray());
            _widgetOpacity.AccessibleName = "组件不透明度";
            Label opacityLabel = SideLabel("不透明度");
            var display = new Panel { Height = Scale(32), BackColor = P.Back };
            display.Controls.Add(_showTitles);
            display.Controls.Add(opacityLabel);
            display.Controls.Add(_widgetOpacity);
            int x = PlaceIn(display, _showTitles, 0) + Scale(20);
            x = PlaceIn(display, opacityLabel, x);
            display.Width = PlaceIn(display, _widgetOpacity, x + Scale(6));
            AddRow("显示", null, display, false);
            WidgetTips.SetToolTip(_showTitles, "今日展开、日期悬停和三日、周视图里显示标题");
            WidgetTips.SetToolTip(_widgetOpacity, "仅影响这三种日历组件");

            _widgetPin = NewCheck(w.Pinned);
            _widgetAutoHide = NewCheck(w.AutoHide);
            _widgetPass = NewCheck(w.ClickThrough);
            _widgetPin.Text = "始终置顶";
            _widgetAutoHide.Text = "贴边隐藏";
            _widgetPass.Text = "鼠标穿透";
            _widgetPin.AccessibleName = "始终置顶";
            _widgetAutoHide.AccessibleName = "贴边隐藏";
            _widgetPass.AccessibleName = "鼠标穿透";
            var behaviour = new Panel { Height = Scale(32), BackColor = P.Back };
            behaviour.Controls.Add(_widgetPin);
            behaviour.Controls.Add(_widgetAutoHide);
            behaviour.Controls.Add(_widgetPass);
            x = 0;
            foreach (CheckBox box in new[] { _widgetPin, _widgetAutoHide, _widgetPass }) x = PlaceIn(behaviour, box, x) + Scale(20);
            behaviour.Width = x - Scale(20);
            AddRow("窗口行为", null, behaviour, false);
            WidgetTips.SetToolTip(_widgetPin, "显示在普通窗口上方，全屏时自动避让");
            WidgetTips.SetToolTip(_widgetAutoHide, "拖到屏幕左侧或右侧收起，移到边缘展开");
            WidgetTips.SetToolTip(_widgetPass, "点击交给下层窗口，临时查看时可拖动");

            _widgetReset = NewButton("恢复位置", Scale(96), false);
            _widgetReset.Click += delegate
            {
                Array.Clear(Settings.Widgets.Locations, 0, 3);
                Array.Clear(Settings.Widgets.Devices, 0, 3);
                Settings.Widgets.Column = "012";
                ApplyWidgets();
            };
            AddRow("组件位置", null, _widgetReset, false);
            WidgetTips.SetToolTip(_widgetReset, "恢复默认排列，清除贴边状态");

            _peekKey = WidgetShortcut("临时查看组件", w.PeekKey);
            _quickKey = WidgetShortcut("快捷新建日程", w.QuickKey);
            Label peekLabel = SideLabel("临时查看"), quickLabel = SideLabel("快捷新建");
            var keys = new Panel { Height = Scale(32), BackColor = P.Back };
            keys.Controls.Add(peekLabel);
            keys.Controls.Add(_peekKey);
            keys.Controls.Add(quickLabel);
            keys.Controls.Add(_quickKey);
            x = PlaceIn(keys, peekLabel, 0);
            x = PlaceIn(keys, _peekKey, x + Scale(6)) + Scale(12);
            x = PlaceIn(keys, quickLabel, x);
            keys.Width = PlaceIn(keys, _quickKey, x + Scale(6));
            _keyStatus = AddRow("快捷键", "", keys, false);
            WidgetTips.SetToolTip(_peekKey, "把组件临时提到最前面并暂停穿透，再按一次或按 Esc 收起");
            WidgetTips.SetToolTip(_quickKey, "直接打开日程编辑器，按 Ctrl+Enter 保存；不依赖组件");
            UpdateWidgetRows();
        }

        private void AddWidgetStyleRow(WidgetKind kind)
        {
            var button = NewButton("调整…", Scale(84), false);
            button.AccessibleName = DesktopWidgetForm.Names[(int)kind] + "的外观与大小";
            button.Click += delegate
            {
                using (var dialog = new WidgetStyleDialog(kind))
                    if (dialog.ShowDialog(this) == DialogResult.OK && _clock != null) _clock.SyncWidgets();
            };
            AddRow("外观与大小", "大小、文字和圆角，这张卡也可单独设置置顶、穿透和透明度", button, false);
        }

        private void BuildCountdownRows(WidgetSettings w)
        {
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
            _widgetTarget = NewCombo(Scale(200), _widgetTargets.IndexOf(w.Target), names.ToArray());
            _widgetTarget.DropDownWidth = Scale(340);
            _widgetTarget.AccessibleName = "倒数日目标";
            var manage = NewButton("管理…", Scale(84), false);
            manage.Click += delegate
            {
                using (var manager = new AgendaManagerForm()) manager.ShowDialog(this);
                if (_clock != null) _clock.UpdateWidgetData();
                int scroll = -_content.AutoScrollPosition.Y;
                BuildPage();
                // 回到原来滚到的位置，接着选目标。
                _content.AutoScrollPosition = new Point(0, scroll);
            };
            var target = new Panel { Height = Scale(32), BackColor = P.Back };
            target.Controls.Add(_widgetTarget);
            target.Controls.Add(manage);
            target.Width = PlaceIn(target, manage, PlaceIn(target, _widgetTarget, 0) + Scale(8));
            AddRow("倒数目标", "卡片显示哪一项的倒数", target, false);
            _important = NewCheck(w.ImportantList);
            _important.AccessibleName = "最近三个重要日";
            AddRow("最近三个重要日", "列表显示最近的倒数日、生日和纪念日", _important, false);
            AddWidgetStyleRow(WidgetKind.Countdown);
        }

        private void BuildMonthRows(WidgetSettings w)
        {
            _calendarView = NewCombo(Scale(146), w.View == 7 ? 2 : w.View == 3 ? 1 : 0, new[] { "月视图", "三日视图", "周视图" });
            _calendarView.AccessibleName = "常驻月历视图";
            AddRow("视图", "大号月视图同时显示农历与节气", _calendarView, false);
            AddWidgetStyleRow(WidgetKind.Month);
        }

        // 页面建完后记下各行在所有组件都展开时的位置，之后启用或关闭组件只做整组显隐和上移。
        private void FinishWidgetLayout()
        {
            _widgetBaseTop = new Dictionary<Control, int>();
            foreach (Control c in _content.Controls) _widgetBaseTop[c] = c.Top;
            UpdateWidgetRows();
        }

        // 没启用的组件收起它的设置行，下面的行整体上移；一个组件都没开时，通用设置置灰。
        private void UpdateWidgetRows()
        {
            var w = Settings.Widgets;
            bool any = w.Any;
            _showTitles.Enabled = _widgetPin.Enabled = _widgetAutoHide.Enabled = _widgetPass.Enabled = any;
            _widgetOpacity.Enabled = _peekKey.Enabled = any;
            _widgetReset.Enabled = any;
            _widgetReset.TextC = any ? P.Text : P.Sub; // 按钮是自绘的，置灰要自己给颜色
            ShowKeyStatus();
            if (_widgetBaseTop == null) return;
            for (int i = 0; i < 3; i++)
            {
                foreach (Control c in _widgetGroups[i]) c.Visible = w.Enabled[i];
                // 展开时开关下面不画线，缩进的设置行才像挂在它下面；收起时就是普通的一行。
                _widgetHeadSep[i].Visible = !w.Enabled[i];
            }
            foreach (Control c in _content.Controls)
            {
                int top, move = 0;
                if (!_widgetBaseTop.TryGetValue(c, out top)) continue;
                for (int i = 0; i < 3; i++)
                    if (!w.Enabled[i] && _widgetGroupHeight[i] > 0 && top >= _widgetGroupTop[i] + _widgetGroupHeight[i])
                        move += _widgetGroupHeight[i];
                c.Top = top - move;
            }
        }

        private void ShowKeyStatus()
        {
            // 说明区只有九个汉字宽，这行右侧排了两个下拉框，提示要短。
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
                _keyStatus.Text = "两个快捷键不能相同";
                _keyStatus.ForeColor = P.Red;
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
            UpdateWidgetRows();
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
            if (_page != 7 || !Enabled) return;
            int scroll = -_content.AutoScrollPosition.Y;
            BuildPage();
            _content.AutoScrollPosition = new Point(0, scroll);
        }
    }
}
