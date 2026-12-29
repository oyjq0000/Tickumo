using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed class ReminderChoiceDialog : ThemedDialog
    {
        private readonly CheckedListBox _rows;
        internal List<ReminderNotice> Choices { get { return _rows.CheckedItems.Cast<ReminderNotice>().ToList(); } }

        internal ReminderChoiceDialog(List<ReminderNotice> notices) : base("稍后提醒", 432, 292)
        {
            ShowInTaskbar = false;
            Controls.Add(new Label { Text = "选择 5 分钟后再次提醒的事项，未勾选的保持不变。",
                Font = _fSub, ForeColor = P.Sub, AutoSize = true, Location = new Point(Scale(20), Scale(52)) });
            _rows = new SettingsList(P, Scale)
            {
                AccessibleName = "需要再次提醒的日程", CheckOnClick = true, Font = _fText, BackColor = P.BtnBg,
                ForeColor = P.Text, BorderStyle = BorderStyle.None, IntegralHeight = false, HorizontalScrollbar = true,
                Location = new Point(Scale(21), Scale(82)), Size = new Size(Scale(390), Scale(139))
            };
            foreach (var item in notices) _rows.Items.Add(item);
            Controls.Add(_rows);
            var cancel = NewBtn("取消", 76, false);
            cancel.Location = new Point(Scale(211), Scale(242));
            cancel.Click += delegate { Close(); };
            Controls.Add(cancel);
            var ok = NewBtn("推迟 5 分钟", 112, true);
            ok.Location = new Point(Scale(299), Scale(242));
            ok.Enabled = false;
            _rows.ItemCheck += (s, e) => ok.Enabled = _rows.CheckedItems.Count + (e.NewValue == CheckState.Checked ? 1 : -1) > 0;
            ok.Click += delegate { if (_rows.CheckedItems.Count != 0) DialogResult = DialogResult.OK; };
            Controls.Add(ok);
        }
    }
}
