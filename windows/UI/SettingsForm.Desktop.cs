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
        private ComboBox _peekKey, _quickKey;
        private Label _keyStatus;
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

        // 页 3 桌面：每行一个组件或悬浮窗，都是「显示开关 + 调整」，各自的设置在弹窗里。

        private void BuildDesktop()
        {
            var w = Settings.Widgets;
            AddPageTitle("桌面");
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
                AddRow(titles[i], notes[i], SwitchRow(cb, adjust), false);
            }

            // 桌面伙伴和订阅额度是同一类东西：桌面上按需显示的悬浮窗。开关留在页上，细节在各自的弹窗里。
            _cbCompanion = NewCheck(Settings.CompanionEnabled);
            RoundButton companion = NewButton("调整", Scale(64), false);
            companion.AccessibleName = "调整桌面伙伴";
            companion.Click += delegate { OpenCompanionDialog(); };
            AddRow("桌面伙伴", "二次元形象、互动动作与深夜关怀，不依赖订阅额度",
                SwitchRow(ShowSwitch(_cbCompanion, "显示桌面伙伴"), companion), false);

            _cbQuota = NewCheck(Settings.QuotaEnabled);
            RoundButton quota = NewButton("调整", Scale(64), false);
            quota.AccessibleName = "调整订阅额度";
            quota.Click += delegate { OpenQuotaDialog(); };
            AddRow("订阅额度", "独立显示紧凑能量条与详情；最多同时展示三个订阅",
                SwitchRow(ShowSwitch(_cbQuota, "显示订阅额度"), quota), false);

            // 两个快捷键为三个组件共用或不属于任何单个组件，留在页面上；
            // 「显示日程标题」只作用于单张卡，在各组件的「调整」弹窗里。
            _peekKey = WidgetShortcut("临时查看组件", w.PeekKey);
            _quickKey = WidgetShortcut("快捷新建日程", w.QuickKey);
            Label peekLabel = _sheet.SideLabel("临时查看"), quickLabel = _sheet.SideLabel("快捷新建");
            var keys = new Panel { Height = Scale(32), BackColor = P.Back };
            keys.Controls.Add(peekLabel);
            keys.Controls.Add(_peekKey);
            keys.Controls.Add(quickLabel);
            keys.Controls.Add(_quickKey);
            int x = _sheet.PlaceIn(keys, peekLabel, 0);
            x = _sheet.PlaceIn(keys, _peekKey, x + Scale(6)) + Scale(12);
            x = _sheet.PlaceIn(keys, quickLabel, x);
            keys.Width = _sheet.PlaceIn(keys, _quickKey, x + Scale(6));
            _keyStatus = AddRow("快捷键", "", keys, false);
            WidgetTips.SetToolTip(_peekKey, "把组件临时提到最前面并暂停穿透，再按一次或按 Esc 收起");
            WidgetTips.SetToolTip(_quickKey, "直接打开日程编辑器，按 Ctrl+Enter 保存；不依赖组件");
            UpdateWidgetState();
        }

        // 一行右侧的「显示开关 + 调整按钮」，五个组件和悬浮窗同一种排法，按钮上下对齐。
        private Panel SwitchRow(CheckBox show, RoundButton adjust)
        {
            var row = new Panel { Height = Scale(32), BackColor = P.Back };
            row.Controls.Add(adjust);
            row.Controls.Add(show);
            row.Width = _sheet.PlaceIn(row, adjust, _sheet.PlaceIn(row, show, 0) + Scale(18));
            return row;
        }

        private CheckBox ShowSwitch(CheckBox check, string accessibleName)
        {
            check.Text = "在桌面显示";
            check.AccessibleName = accessibleName;
            return check;
        }

        // 一个组件都没开时，只对组件生效的临时查看快捷键置灰。
        private void UpdateWidgetState()
        {
            _peekKey.Enabled = Settings.Widgets.Any;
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

        // 桌面页的保存。两个快捷键相同时撤回这次选择，页上其余开关照常生效。
        private void ApplyDesktop()
        {
            var w = Settings.Widgets;
            if (_peekKey.SelectedIndex < 0 || _quickKey.SelectedIndex < 0) return;
            string peek = KeysAvailable[_peekKey.SelectedIndex], quick = KeysAvailable[_quickKey.SelectedIndex];
            bool conflict = peek != "" && peek == quick;
            if (conflict)
            {
                _building = true;
                try
                {
                    _peekKey.SelectedIndex = Array.IndexOf(KeysAvailable, w.PeekKey);
                    _quickKey.SelectedIndex = Array.IndexOf(KeysAvailable, w.QuickKey);
                }
                finally { _building = false; }
            }
            else
            {
                w.PeekKey = peek;
                w.QuickKey = quick;
            }
            for (int i = 0; i < 3; i++) w.Enabled[i] = _widgetChecks[i].Checked;
            Settings.Save();
            if (_clock != null && !_clock.IsDisposed) _clock.SyncDesktopFeatures();
            if (!conflict) UpdateWidgetState();
            else
            {
                _keyStatus.Text = "两个快捷键不能相同";
                _keyStatus.ForeColor = P.Red;
            }
        }

        // 「桌面伙伴」弹窗：活跃度和自定义形象。显示开关留在桌面页上。
        internal void OpenCompanionDialog()
        {
            using (var dialog = new CompanionDialog(_clock)) dialog.ShowDialog(this);
        }

        // 「订阅额度」弹窗：阈值、配色、刷新和来源。显示开关留在桌面页上。
        internal void OpenQuotaDialog()
        {
            using (var dialog = new QuotaDialog(_clock)) dialog.ShowDialog(this);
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
            if (_page == DesktopPage && Enabled) BuildPage();
        }
    }
}
