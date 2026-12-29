using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace ChinaClock
{
    // 单条日程编辑（日程管理弹窗调起）：结构化字段 + 保存行预览，杜绝手写格式出错
    internal sealed class AgendaEditForm : ThemedDialog
    {
        private static readonly string[] KindNames = { "一次性日程", "跨天日程", "每年公历", "每年农历", "倒数日", "每天", "每周", "工作日" };

        private ComboBox _cboKind, _lead;
        private readonly System.Collections.Generic.List<int> _leadValues =
            new System.Collections.Generic.List<int>(AgendaRuleOptions.Leads);
        private DateTimePicker _d1, _d2;
        private NumericUpDown _nudSM, _nudSD, _nudLM, _nudLD, _nudAdv;
        private CheckBox _cbTime;
        private DateTimePicker _dTime;
        private TextBox _tbText;
        private Label _lblD1, _lblD2, _preview;
        private Panel _dyn;
        public AgendaItem Result;    // 保存成功时的条目

        internal static AgendaEditForm NewForDay(DateTime day, int kind)
        {
            var dialog = new AgendaEditForm(null, day);
            dialog._nudSM.Value = day.Month;
            dialog._nudSD.Value = day.Day;
            int year, month, date;
            bool leap;
            if (CalendarData.InLunarRange(day))
            {
                CalendarData.LunarOf(day, out year, out month, out leap, out date);
                dialog._nudLM.Value = month;
                dialog._nudLD.Value = date;
            }
            dialog._cboKind.SelectedIndex = kind;
            dialog.Text = kind == 4 ? "新建倒数日" : "新建生日";
            return dialog;
        }

        public AgendaEditForm(AgendaItem src)
            : this(src, MainClock.Now)
        {
        }

        internal AgendaEditForm(AgendaItem src, DateTime now)
            : base(src == null ? "添加日程" : "编辑日程", 420, 426)
        {
            DateTime today = PickerDate(now.Date);
            int padL = Scale(20), padR = Scale(20);
            // 每行按中心线对齐。复合字段拆成等宽两列，外沿与单个输入框一致。
            int fieldX = Scale(124), fieldWidth = ClientSize.Width - padR - fieldX;
            int half = (fieldWidth - Scale(28)) / 2, second = fieldWidth - half;
            int y = Scale(63);

            // 类型
            FieldLabel(padL, y, "类型");
            _cboKind = new RoundComboBox(P, Scale(30)) { Font = _fText, AccessibleName = "类型", Width = fieldWidth };
            CenterField(_cboKind, fieldX, y);
            foreach (string s in KindNames) _cboKind.Items.Add(s);
            _cboKind.SelectedIndexChanged += delegate { SyncKind(); UpdatePreview(); };
            Controls.Add(_cboKind);
            y += Scale(40);

            // 提前提醒（N 天前弹提醒，0=不提前；对 一次性/跨天/每年公历/每年农历/倒数 生效——
            // 农历按当年实际发生日换算，见 AdvanceDue 的 TryNextLunarOccurrence）
            FieldLabel(padL, y, "提前天数");
            _nudAdv = new RoundNumericUpDown { BackColor = P.FieldBg, ForeColor = P.Text, BorderColor = P.FieldBorder, Accent = P.Link };
            _nudAdv.Minimum = 0;
            _nudAdv.Maximum = 99;
            _nudAdv.Font = _fText;
            _nudAdv.AccessibleName = "提前提醒天数";
            _nudAdv.Size = new Size(half, Scale(24));
            CenterField(_nudAdv, fieldX, y);
            _nudAdv.Value = src != null && src.AdvanceDays > 0 ? src.AdvanceDays : 0;
            _nudAdv.ValueChanged += delegate { UpdatePreview(); };
            Controls.Add(_nudAdv);
            Label lAdv2 = new Label();
            lAdv2.Text = "天（0 表示不提前）";
            lAdv2.Font = _fSub;
            lAdv2.ForeColor = P.Sub;
            lAdv2.BackColor = P.Back;
            lAdv2.AutoSize = true;
            CenterField(lAdv2, _nudAdv.Right + Scale(8), y);
            Controls.Add(lAdv2);
            y += Scale(40);

            // 日期 / 月日 动态区（随类型切换显隐与文案）
            _lblD1 = FieldLabel(padL, y, "日期");
            _dyn = new DbPanel();
            _dyn.Size = new Size(fieldWidth, Scale(34));
            CenterField(_dyn, fieldX, y);
            _dyn.BackColor = P.Back;
            Controls.Add(_dyn);
            DateTime start = src == null ? today : src.Date;
            if (start < DateTimePicker.MinimumDateTime || start > DateTimePicker.MaximumDateTime) start = today;
            _d1 = MakeDate(start);
            CenterField(_d1, 0, _dyn.Height / 2);
            _d1.ValueChanged += delegate { UpdatePreview(); };
            _dyn.Controls.Add(_d1);
            _lblD2 = new Label();
            _lblD2.TextAlign = ContentAlignment.MiddleCenter;
            _lblD2.Font = _fText;
            _lblD2.ForeColor = P.Text;
            _lblD2.BackColor = P.Back;
            _lblD2.Bounds = new Rectangle(half, 0, second - half, _dyn.Height);
            _dyn.Controls.Add(_lblD2);
            _d2 = MakeDate(PickerDate(src != null && src.EndDate > src.Date ? src.EndDate : today.AddDays(1)));
            _d2.AccessibleName = "结束日期";
            _d2.Width = half;
            CenterField(_d2, second, _dyn.Height / 2);
            _d2.ValueChanged += delegate { UpdatePreview(); };
            _dyn.Controls.Add(_d2);
            _nudSM = MakeNud("公历月", 12, src != null && src.SolarMonth > 0 ? src.SolarMonth : 1, 0);
            _nudSD = MakeNud("公历日", 31, src != null && src.SolarDay > 0 ? src.SolarDay : 1, second);
            _nudLM = MakeNud("农历月", 12, src != null && src.LunarMonth > 0 ? src.LunarMonth : 1, 0);
            _nudLD = MakeNud("农历日", 30, src != null && src.LunarDay > 0 ? src.LunarDay : 1, second);
            y += Scale(40);

            // 时间（勾选「定时提醒」后用选择器挑时:分，避免手写格式出错）
            FieldLabel(padL, y, "时间");
            _cbTime = new SettingsCheck(P, Scale);
            _cbTime.Text = "定时提醒";
            _cbTime.Font = _fText;
            _cbTime.ForeColor = P.Text;
            _cbTime.BackColor = P.Back;
            _cbTime.AutoSize = true;
            CenterField(_cbTime, fieldX, y);
            Controls.Add(_cbTime);
            _dTime = new DateTimePicker();
            _dTime.Format = DateTimePickerFormat.Custom;
            _dTime.CustomFormat = "HH:mm";
            _dTime.Value = PickerDate(today.AddHours(now.Hour).AddMinutes(now.Minute));
            _dTime.ShowUpDown = true;
            _dTime.Font = _fText;
            _dTime.AccessibleName = "提醒时间";
            _dTime.Size = new Size(half, Scale(24));
            CenterField(_dTime, fieldX + second, y);
            _dTime.Enabled = false;
            _dTime.ValueChanged += delegate { UpdatePreview(); };
            Controls.Add(_dTime);
            _cbTime.CheckedChanged += delegate { _dTime.Enabled = _cbTime.Checked; UpdatePreview(); };
            if (src != null && src.Time != null)
            {
                int hh, mm;
                string[] tt = src.Time.Split(':');
                if (tt.Length == 2 && int.TryParse(tt[0], out hh) && int.TryParse(tt[1], out mm)
                    && hh >= 0 && hh < 24 && mm >= 0 && mm < 60)
                {
                    _dTime.Value = PickerDate(today.AddHours(hh).AddMinutes(mm));
                    _cbTime.Checked = true; // 触发启用 + 预览
                }
            }
            y += Scale(40);

            FieldLabel(padL, y, "提醒时间");
            _lead = new RoundComboBox(P, Scale(30)) { Font = _fText, AccessibleName = "定时提醒时间", Enabled = _cbTime.Checked,
                Width = fieldWidth };
            CenterField(_lead, fieldX, y);
            _lead.Items.AddRange(AgendaRuleOptions.LeadLabels);
            int lead = src == null ? -1 : src.LeadMinutes;
            if (!_leadValues.Contains(lead))
            {
                _leadValues.Add(lead);
                _lead.Items.Add("提前 " + lead + " 分钟");
            }
            _lead.SelectedIndex = _leadValues.IndexOf(lead);
            _lead.SelectedIndexChanged += delegate { UpdatePreview(); };
            _cbTime.CheckedChanged += delegate { _lead.Enabled = _cbTime.Checked; };
            Controls.Add(_lead);
            y += Scale(27);
            // 内容（整行）
            Label lc = new Label();
            lc.Text = "内容";
            lc.Font = _fText;
            lc.ForeColor = P.Text;
            lc.BackColor = P.Back;
            lc.AutoSize = true;
            lc.Location = new Point(padL, y);
            Controls.Add(lc);
            y += Scale(22);
            _tbText = new TextBox { AccessibleName = "日程内容" };
            if (src != null) _tbText.Text = src.Text;
            Panel box = NewTextWrap(_tbText, ClientSize.Width - padL - padR, Scale(46));
            box.Location = new Point(padL, y);
            Controls.Add(box);
            _tbText.TextChanged += delegate { UpdatePreview(); };
            y += Scale(56);

            // 保存预览：将写入的规范行（用户无需记格式）
            _preview = new Label();
            _preview.Font = _fSub;
            _preview.ForeColor = P.Sub;
            _preview.BackColor = P.Back;
            _preview.AutoSize = false;
            _preview.UseMnemonic = false;
            _preview.AutoEllipsis = true;
            _preview.Size = new Size(ClientSize.Width - padL - padR, Scale(40));
            _preview.Location = new Point(padL, y);
            Controls.Add(_preview);

            // 保存 / 取消
            RoundButton cancel = NewBtn("取消", 72, false);
            cancel.TabStop = true;
            cancel.Location = new Point(ClientSize.Width - padR - Scale(90) - cancel.Width, ClientSize.Height - Scale(44));
            cancel.Click += delegate { Close(); };
            Controls.Add(cancel);
            RoundButton ok = NewBtn("保存", 80, true);
            ok.TabStop = true;
            ok.AccessibleDescription = "Ctrl+Enter 保存日程";
            ok.Location = new Point(ClientSize.Width - padR - ok.Width, cancel.Top);
            ok.Click += delegate { Save(); };
            Controls.Add(ok);

            _cboKind.SelectedIndex = KindIndexOf(src); // 触发 SyncKind + UpdatePreview
            UpdatePreview();
            Shown += delegate { _tbText.Focus(); _tbText.Select(_tbText.TextLength, 0); };
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Enter)) { Save(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private static void CenterField(Control field, int x, int center)
        {
            int height = field.AutoSize ? field.GetPreferredSize(Size.Empty).Height : field.Height;
            field.Location = new Point(x, center - height / 2);
        }

        private Label FieldLabel(int x, int y, string text)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = _fText;
            l.ForeColor = P.Text;
            l.BackColor = P.Back;
            l.AutoSize = true;
            CenterField(l, x, y);
            Controls.Add(l);
            return l;
        }

        private NumericUpDown MakeNud(string name, int max, int val, int x)
        {
            NumericUpDown n = new RoundNumericUpDown { BackColor = P.FieldBg, ForeColor = P.Text, BorderColor = P.FieldBorder, Accent = P.Link };
            n.AccessibleName = name;
            n.Minimum = 1;
            n.Maximum = max;
            n.Value = val;
            n.Font = _fText;
            n.Width = _d2.Width;
            CenterField(n, x, _dyn.Height / 2);
            n.ValueChanged += delegate { UpdatePreview(); };
            _dyn.Controls.Add(n);
            return n;
        }

        private static DateTime PickerDate(DateTime date)
        {
            if (date < DateTimePicker.MinimumDateTime) return DateTimePicker.MinimumDateTime;
            if (date > DateTimePicker.MaximumDateTime) return DateTimePicker.MaximumDateTime;
            return date;
        }

        private static int KindIndexOf(AgendaItem src)
        {
            if (src == null) return 0;
            if (src.Repeat != "") return Array.IndexOf(KindNames, src.Repeat);
            if (src.Countdown) return 4;
            if (src.LunarMonth > 0) return 3;
            if (src.SolarMonth > 0) return 2;
            return src.EndDate > src.Date ? 1 : 0;
        }

        private void SyncKind()
        {
            if (_dyn == null || _lblD1 == null) return;
            int k = _cboKind.SelectedIndex;
            if (k < 0) k = 0;
            bool multi = k == 1, solar = k == 2, lunar = k == 3;
            _lblD1.Text = multi ? "起止日期" : (k == 4 ? "目标日" : (solar || lunar ? "月 / 日" : "日期"));
            _d1.AccessibleName = multi ? "开始日期" : _lblD1.Text;
            _d1.Width = multi ? _d2.Width : _dyn.Width;
            _d1.Visible = !solar && !lunar;
            _lblD2.Text = multi ? "至" : "/";
            _lblD2.Visible = multi || solar || lunar;
            _d2.Visible = multi;
            _nudSM.Visible = solar;
            _nudSD.Visible = solar;
            _nudLM.Visible = lunar;
            _nudLD.Visible = lunar;
        }

        // 从当前字段构建条目；不完整/非法时返回 null 并给出错误文案（保存前预览共用）
        private AgendaItem TryBuild(out string line, out string err)
        {
            line = null;
            err = null;
            if (_tbText == null) return null;
            string text = _tbText.Text.Trim();
            if (text.Length == 0) { err = "内容不能为空。"; return null; }
            string time = _cbTime.Checked ? _dTime.Value.ToString("HH:mm", CultureInfo.InvariantCulture) : null;
            AgendaItem it = new AgendaItem();
            it.AdvanceDays = (int)_nudAdv.Value;
            int k = _cboKind.SelectedIndex;
            if (k < 0) k = 0;
            if (k == 0 || k >= 5)
            {
                if (k >= 5) it.Repeat = KindNames[k];
                it.Date = _d1.Value.Date;
            }
            else if (k == 1)
            {
                it.Date = _d1.Value.Date;
                it.EndDate = _d2.Value.Date;
                if (it.EndDate < it.Date) { err = "结束日期早于开始日期。"; return null; }
            }
            else if (k == 2)
            {
                it.SolarMonth = (int)_nudSM.Value;
                it.SolarDay = (int)_nudSD.Value;
                // 审查 R06：表单与解析器共用同一月日规则——此前 02-31 能保存成功，
                // 重新加载时被 ParseLine 拒绝，条目"凭空消失"。02-29 按约定合法（闰年生效）
                if (it.SolarDay > DateTime.DaysInMonth(2000, it.SolarMonth))
                { err = "公历 " + it.SolarMonth.ToString("00", CultureInfo.InvariantCulture) + " 月没有 "
                    + it.SolarDay.ToString("00", CultureInfo.InvariantCulture) + " 日（02-29 闰年生效）。"; return null; }
            }
            else if (k == 3)
            {
                it.LunarMonth = (int)_nudLM.Value;
                it.LunarDay = (int)_nudLD.Value;
                // 农历大月 30、小月 29：三十并非每月都有，允许录入（当年不存在则农历
                // 换算自动顺延说明见 AdvanceDue），但 1~30 范围外的组合不产生
                if (it.LunarDay < 1 || it.LunarDay > 30) { err = "农历日需在 1~30。"; return null; }
            }
            else
            {
                it.Countdown = true;
                it.Date = _d1.Value.Date;
            }
            it.Time = time;
            if (time != null) it.LeadMinutes = _leadValues[_lead.SelectedIndex];
            it.Text = text;
            return it.TryBuild(AgendaStore.ParseLine, out line, out err) ? it : null;
        }

        private void UpdatePreview()
        {
            if (_preview == null) return;
            string line, err;
            AgendaItem it = TryBuild(out line, out err);
            bool empty = string.IsNullOrWhiteSpace(_tbText.Text);
            _preview.ForeColor = it != null || empty ? P.Sub : P.Warning;
            _preview.Text = it != null ? (it.LocalRule ? "仅本地保存　" : "日程预览　") + line
                : empty ? "输入内容后显示预览。" : err;
        }

        private void Save()
        {
            string line, err;
            AgendaItem it = TryBuild(out line, out err);
            if (it == null) { MessageBox.Show(err, Text); return; }
            Result = it;
            DialogResult = DialogResult.OK;
        }
    }
}
