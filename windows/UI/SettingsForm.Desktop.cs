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
        private Label _keyStatus, _quickStatus;
        private static readonly string[] KeysAvailable = new[] { "" }.Concat(
            "KNABDEFGHIJLMOPQRSTUVWXYZ".Select(c => c.ToString())).ToArray();

        private ComboBox WidgetShortcut(string name, string key)
        {
            var combo = NewCombo(Scale(168), Array.IndexOf(KeysAvailable, key),
                KeysAvailable.Select(k => k == "" ? "关闭" : "Ctrl + Alt + " + k).ToArray());
            combo.AccessibleName = name;
            return combo;
        }

        // 页 4 桌面：每行一个组件或悬浮窗，都是「显示开关 + 调整」，各自的设置在弹窗里。

        private void BuildDesktop()
        {
            var w = Settings.Widgets;
            AddPageTitle("桌面");
            string[] titles = { "今日小卡", "倒数日", "常驻月历" };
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
                _sheet.AddRow(titles[i], SwitchRow(cb, adjust));
            }

            // 桌面伙伴和订阅额度是同一类东西：桌面上按需显示的悬浮窗。开关留在页上，细节在各自的弹窗里。
            _cbCompanion = NewCheck(Settings.CompanionEnabled);
            RoundButton companion = NewButton("调整", Scale(64), false);
            companion.AccessibleName = "调整桌面伙伴";
            companion.Click += delegate { OpenCompanionDialog(); };
            _sheet.AddRow("桌面伙伴", SwitchRow(ShowSwitch(_cbCompanion, "显示桌面伙伴"), companion));

            _cbQuota = NewCheck(Settings.QuotaEnabled);
            RoundButton quota = NewButton("调整", Scale(64), false);
            quota.AccessibleName = "调整订阅额度";
            quota.Click += delegate { OpenQuotaDialog(); };
            _sheet.AddRow("订阅额度", SwitchRow(ShowSwitch(_cbQuota, "显示订阅额度"), quota),
                "显示订阅的剩余额度，最多同时查看三个订阅。");

            // 两个快捷键为三个组件共用或不属于任何单个组件，留在页面上；
            // 「显示日程标题」只作用于单张卡，在各组件的「调整」弹窗里。
            _peekKey = WidgetShortcut("临时查看组件", w.PeekKey);
            _quickKey = WidgetShortcut("快捷新建日程", w.QuickKey);
            _keyStatus = _sheet.AddRow("临时查看组件", _peekKey,
                "临时置顶日历组件并暂停鼠标穿透。再按一次快捷键或按 Esc 收起。", "");
            _quickStatus = _sheet.AddRow("快捷新建日程", _quickKey, status: "");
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

        private void ShowKeyStatus()
        {
            bool peekBusy = _clock != null && _clock.PeekUnavailable;
            bool quickBusy = _clock != null && _clock.QuickUnavailable;
            _keyStatus.Text = peekBusy ? "快捷键已被占用" : !Settings.Widgets.Any ? "启用日历组件后可用" : "";
            _keyStatus.ForeColor = peekBusy ? P.Red : P.Sub;
            _quickStatus.Text = quickBusy ? "快捷键已被占用" : "";
            _quickStatus.ForeColor = quickBusy ? P.Red : P.Sub;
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
            UpdateWidgetState();
            if (conflict)
            {
                var status = quick != w.QuickKey ? _quickStatus : _keyStatus;
                status.Text = "两个快捷键不能相同";
                status.ForeColor = P.Red;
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
