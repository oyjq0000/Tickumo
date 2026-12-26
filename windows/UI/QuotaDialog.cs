using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace ChinaClock
{
    // 「订阅额度」弹窗：低额提醒、配色、刷新间隔和要展示的来源。显示开关在设置窗的「桌面」页上。
    internal sealed class QuotaDialog : RowDialog
    {
        private const int DialogWidth = 560, DialogHeight = 584;
        private static readonly int[] _quotaRefreshOptions = { 1, 5, 10, 30, 60 };

        private readonly ClockForm _clock;
        private int[] _quotaRefreshValues = new int[0];
        private RoundNumericUpDown _numQuotaWarning;
        private RoundButton[] _quotaColorButtons;
        private readonly List<CheckBox> _quotaProviderChecks = new List<CheckBox>();
        private readonly List<string> _quotaSelectionOrder = new List<string>();
        private QuotaSourceInfo[] _quotaSources = new QuotaSourceInfo[0];
        private Label _quotaSelectionHint;
        private bool _quotaSelectionChanging;
        private Timer _quotaStatusTimer;
        private Label _quotaStatusLabel;
        private RoundButton _quotaRefreshButton;
        private ComboBox _cboQuotaRefresh;

        internal QuotaDialog(ClockForm clock) : base("订阅额度", DialogWidth, DialogHeight)
        {
            _clock = clock;
            Disposed += delegate
            {
                if (_quotaStatusTimer != null) { _quotaStatusTimer.Stop(); _quotaStatusTimer.Dispose(); }
            };
            Build();
        }

        // 「重新扫描」会整块重排：清空面板后从头再排一遍。
        private void Build()
        {
            _building = true;
            try
            {
                ClearSheet();
                _quotaProviderChecks.Clear();
                _quotaSelectionOrder.Clear();
                _quotaSelectionHint = null;
                if (_quotaStatusTimer != null) { _quotaStatusTimer.Stop(); _quotaStatusTimer.Dispose(); _quotaStatusTimer = null; }
                _quotaStatusLabel = null;
                _quotaRefreshButton = null;

                _numQuotaWarning = new RoundNumericUpDown
                {
                    Minimum = 0,
                    Maximum = 99,
                    Value = Settings.QuotaWarningPercent,
                    Size = new Size(Scale(90), Scale(28)),
                    AccessibleName = "低额提醒阈值",
                    BorderColor = P.Border,
                    Accent = P.Accent,
                    BackColor = P.BtnBg
                };
                _numQuotaWarning.ValueChanged += delegate { Apply(); };
                AddRow("低额提醒", "低于该百分比时提醒；0 表示仅在耗尽时提醒", _numQuotaWarning, false);

                Panel colors = new Panel { Size = new Size(Scale(320), Scale(30)), BackColor = P.Back };
                _quotaColorButtons = new RoundButton[3];
                string[] labels = { "正常", "偏低", "耗尽" };
                string[] accessibleNames = { "血条正常颜色", "血条偏低颜色", "血条耗尽颜色" };
                for (int i = 0; i < _quotaColorButtons.Length; i++)
                {
                    int index = i;
                    RoundButton swatch = new RoundButton
                    {
                        Text = labels[i],
                        AccessibleName = accessibleNames[i],
                        Size = new Size(Scale(66), Scale(28)),
                        Location = new Point(i * Scale(74), 0),
                        Font = _fBtn,
                        Primary = true,
                        Accent = P.Accent
                    };
                    swatch.Click += delegate { ChooseQuotaColor(index); };
                    _quotaColorButtons[i] = swatch;
                    colors.Controls.Add(swatch);
                }
                RoundButton resetColors = NewButton("恢复主题色", Scale(92), false);
                resetColors.Location = new Point(Scale(228), 0);
                resetColors.Click += delegate
                {
                    Settings.QuotaNormalColor = Settings.QuotaWarningColor = Settings.QuotaDepletedColor = "";
                    UpdateQuotaColorButtons();
                    Apply();
                };
                colors.Controls.Add(resetColors);
                UpdateQuotaColorButtons();
                AddRow("能量条配色", "三种状态可分别配色", colors, false);

                _quotaRefreshValues = QuotaRefreshValues(Settings.QuotaRefreshMinutes);
                string[] intervals = new string[_quotaRefreshValues.Length];
                for (int i = 0; i < intervals.Length; i++) intervals[i] = _quotaRefreshValues[i] + " 分钟";
                int selected = Array.IndexOf(_quotaRefreshValues, Settings.QuotaRefreshMinutes);
                _cboQuotaRefresh = NewCombo(Scale(130), selected, intervals);
                AddRow("自动刷新间隔", "只读查询已选订阅；单个来源失败不会影响其他来源", _cboQuotaRefresh, false);

                string discoveryError = "";
                _quotaSources = new QuotaSourceInfo[0];
                try
                {
                    if (_clock != null && !_clock.IsDisposed) _quotaSources = _clock.GetQuotaSources(out discoveryError);
                    else
                    {
                        using (QuotaService discovery = new QuotaService(false))
                            _quotaSources = discovery.GetAvailableSources(out discoveryError);
                    }
                }
                catch (Exception ex)
                {
                    discoveryError = QuotaService.SafeError(ex);
                    _quotaSources = new QuotaSourceInfo[0];
                }
                string[] selectedIds = QuotaSourceSelection.SelectedIds(_quotaSources);
                _quotaSelectionOrder.AddRange(selectedIds);

                Panel group = new Panel { Size = new Size(Scale(440), Scale(162)), BackColor = P.Back };
                Panel list = new Panel
                {
                    Size = new Size(group.Width, Scale(128)),
                    BackColor = P.Back,
                    AutoScroll = true,
                    AccessibleName = "选择要展示的订阅，最多三个"
                };
                for (int i = 0; i < _quotaSources.Length; i++)
                {
                    QuotaSourceInfo source = _quotaSources[i];
                    CheckBox cb = new CheckBox
                    {
                        Text = source.Name + (source.IsCurrent ? "（当前使用）" : "")
                        + (source.IsSupported ? "" : " · " + source.UnsupportedReason),
                        Tag = source.Id,
                        Checked = Array.IndexOf(selectedIds, source.Id) >= 0,
                        Enabled = source.IsSupported,
                        AutoSize = false,
                        Size = new Size(group.Width - Scale(24), Scale(28)),
                        Location = new Point(0, i * Scale(30)),
                        Font = _fBtn,
                        ForeColor = source.IsSupported ? P.Text : P.Sub,
                        BackColor = P.Back,
                        AccessibleName = "展示订阅 " + source.Name
                    };
                    cb.CheckedChanged += QuotaSourceCheckedChanged;
                    _quotaProviderChecks.Add(cb);
                    list.Controls.Add(cb);
                }
                if (_quotaSources.Length == 0)
                {
                    Label empty = new Label
                    {
                        Text = discoveryError.Length > 0 ? discoveryError : "未发现可自动配置的额度来源；请确认 CC Switch 中已启用额度查询",
                        AutoSize = false,
                        Size = new Size(group.Width - Scale(16), Scale(70)),
                        Location = new Point(0, Scale(12)),
                        Font = _fBtn,
                        ForeColor = P.Sub,
                        BackColor = P.Back
                    };
                    list.Controls.Add(empty);
                }
                _quotaSelectionHint = new Label
                {
                    Location = new Point(0, Scale(134)),
                    Size = new Size(group.Width, Scale(24)),
                    Font = _fSub,
                    ForeColor = P.Sub,
                    BackColor = P.Back
                };
                group.Controls.Add(list);
                group.Controls.Add(_quotaSelectionHint);
                AddRowFull("展示订阅", "自动发现已启用额度查询的来源；当前使用优先，最多三个，勾选后自动保存", group);
                UpdateQuotaSelectionState();

                Panel discoveryButtons = new Panel { Size = new Size(Scale(206), Scale(32)), BackColor = P.Back };
                RoundButton scan = NewButton("重新扫描", Scale(96), false);
                scan.AccessibleName = "重新扫描额度来源";
                RoundButton pluginInfo = NewButton("插件信息", Scale(96), false);
                pluginInfo.AccessibleName = "额度插件信息";
                pluginInfo.Location = new Point(scan.Width + Scale(14), 0);
                discoveryButtons.Controls.Add(scan);
                discoveryButtons.Controls.Add(pluginInfo);
                AddRow("自动发现", "装了 CC Switch 就能用，无需填写 Token", discoveryButtons, false);
                scan.Click += delegate { Build(); };
                pluginInfo.Click += delegate
                {
                    try { MessageBox.Show(this, QuotaPluginCatalog.UserSummary(), Brand.DisplayName + " · 来源插件"); }
                    catch (Exception ex) { MessageBox.Show(this, QuotaService.SafeError(ex), Brand.DisplayName); }
                };

                RoundButton refresh = NewButton("立即刷新", Scale(96), false);
                _quotaRefreshButton = refresh;
                _quotaStatusLabel = AddRow("额度数据", _clock != null ? _clock.QuotaStatusText() : "CC Switch 数据源已就绪", refresh, false);
                refresh.Click += delegate
                {
                    if (_clock != null && !_clock.IsDisposed) _clock.RefreshQuota();
                    UpdateQuotaStatus();
                };
                _quotaStatusTimer = new Timer { Interval = 500 };
                _quotaStatusTimer.Tick += delegate { UpdateQuotaStatus(); };
                _quotaStatusTimer.Start();
                UpdateQuotaStatus();
                FinishSheet();
            }
            finally { _building = false; }
        }

        internal static int[] QuotaRefreshValues(int current)
        {
            List<int> values = new List<int>(_quotaRefreshOptions);
            if (!values.Contains(current)) values.Add(current);
            values.Sort();
            return values.ToArray();
        }

        private void UpdateQuotaColorButtons()
        {
            if (_quotaColorButtons == null) return;
            for (int i = 0; i < _quotaColorButtons.Length; i++)
            {
                Color color = QuotaAppearance.ForHealth((QuotaHealth)i, P);
                RoundButton button = _quotaColorButtons[i];
                button.Primary = true;
                button.Accent = color;
                int brightness = (color.R * 299 + color.G * 587 + color.B * 114) / 1000;
                button.TextC = brightness >= 140 ? Color.FromArgb(32, 32, 32) : Color.White;
                button.Invalidate();
            }
        }

        private void ChooseQuotaColor(int index)
        {
            using (ColorDialog dialog = new ColorDialog())
            {
                dialog.FullOpen = true;
                dialog.Color = QuotaAppearance.ForHealth((QuotaHealth)index, P);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string value = QuotaAppearance.Html(dialog.Color);
                if (index == 0) Settings.QuotaNormalColor = value;
                else if (index == 1) Settings.QuotaWarningColor = value;
                else Settings.QuotaDepletedColor = value;
            }
            UpdateQuotaColorButtons();
            Apply();
        }

        private void UpdateQuotaStatus()
        {
            if (_clock == null || _clock.IsDisposed) return;
            bool refreshing = _clock.QuotaIsRefreshing();
            if (_quotaStatusLabel != null && !_quotaStatusLabel.IsDisposed)
                _quotaStatusLabel.Text = _clock.QuotaStatusText();
            if (_quotaRefreshButton != null && !_quotaRefreshButton.IsDisposed)
            {
                _quotaRefreshButton.Enabled = Settings.QuotaEnabled && !refreshing;
                _quotaRefreshButton.Text = !Settings.QuotaEnabled ? "启用后可刷新" : (refreshing ? "刷新中…" : "立即刷新");
            }
        }

        private void QuotaSourceCheckedChanged(object sender, EventArgs e)
        {
            if (_building || _quotaSelectionChanging) return;
            CheckBox changed = sender as CheckBox;
            if (changed == null) return;
            string id = changed.Tag as string;
            if (changed.Checked)
            {
                if (!_quotaSelectionOrder.Contains(id) && _quotaSelectionOrder.Count < QuotaSourceSelection.MaxVisibleSources)
                    _quotaSelectionOrder.Add(id);
                if (_quotaSelectionOrder.Count > QuotaSourceSelection.MaxVisibleSources) return;
            }
            else _quotaSelectionOrder.Remove(id);

            _quotaSelectionChanging = true;
            try
            {
                // 防御非法状态：超过三个时回退当前操作，不覆盖此前选择。
                if (changed.Checked && !_quotaSelectionOrder.Contains(id)) changed.Checked = false;
                Settings.QuotaProviderInstanceIds = _quotaSelectionOrder.ToArray();
                Settings.QuotaProviderSelectionSaved = true;
                Settings.Save();
                UpdateQuotaSelectionState();
                if (_clock != null && !_clock.IsDisposed)
                {
                    _clock.RefreshSettings();
                    if (Settings.QuotaEnabled) _clock.RestartQuotaRefresh();
                }
            }
            finally { _quotaSelectionChanging = false; }
        }

        private void UpdateQuotaSelectionState()
        {
            int count = _quotaSelectionOrder.Count;
            foreach (CheckBox cb in _quotaProviderChecks)
            {
                QuotaSourceInfo source = null;
                foreach (QuotaSourceInfo candidate in _quotaSources)
                    if (candidate.Id == (string)cb.Tag) { source = candidate; break; }
                cb.Enabled = source != null && source.IsSupported && (cb.Checked || count < QuotaSourceSelection.MaxVisibleSources);
            }
            if (_quotaSelectionHint != null)
                _quotaSelectionHint.Text = "已选 " + count + "/" + QuotaSourceSelection.MaxVisibleSources
                    + (count >= QuotaSourceSelection.MaxVisibleSources ? " · 已达上限，取消一个后可改选" : " · 可以全部取消");
        }

        protected override void Apply()
        {
            if (_building) return;
            if (_cboQuotaRefresh.SelectedIndex >= 0 && _cboQuotaRefresh.SelectedIndex < _quotaRefreshValues.Length)
                Settings.QuotaRefreshMinutes = _quotaRefreshValues[_cboQuotaRefresh.SelectedIndex];
            if (_numQuotaWarning != null)
                Settings.QuotaWarningPercent = Decimal.ToInt32(_numQuotaWarning.Value);
            Settings.Save();
            if (_clock != null && !_clock.IsDisposed) _clock.RefreshSettings();
        }
    }
}
