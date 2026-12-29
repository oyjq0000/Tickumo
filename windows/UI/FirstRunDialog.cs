using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace ChinaClock
{
    // 便携版没有安装向导。仅在正常运行且还没有用户数据目录时提示一次。
    internal sealed class FirstRunDialog : ThemedDialog
    {
        private readonly CheckBox _autoStart;

        internal static bool TryBegin(string dataDir)
        {
            if (Directory.Exists(dataDir)) return false;
            try
            {
                // 即使用户关闭欢迎窗、且从未保存设置，下次也不应重复打扰。
                Directory.CreateDirectory(dataDir);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public FirstRunDialog() : base("欢迎使用" + Brand.DisplayName, 380, 194)
        {
            StartPosition = FormStartPosition.CenterScreen;
            Controls.Add(new Label {
                Text = "左键点击任务栏时钟查看日历，右键可新建日程。",
                Font = _fText, ForeColor = P.Text, AutoSize = true,
                Location = new Point(Scale(17), Scale(51))
            });
            _autoStart = new SettingsCheck(P, Scale) {
                Text = "开机自启（推荐）", Checked = true, AutoSize = true,
                Font = _fText, ForeColor = P.Text, BackColor = P.Back,
                Location = new Point(Scale(20), Scale(85)), TabIndex = 0
            };
            Controls.Add(_autoStart);
            Controls.Add(new Label {
                Text = "可随时在「设置 → 关于与更新」中更改。",
                Font = _fSub, ForeColor = P.Sub, AutoSize = true,
                Location = new Point(Scale(36), Scale(109))
            });
            var done = NewBtn("开始使用", 96, true);
            done.Name = "start";
            done.AccessibleRole = AccessibleRole.PushButton;
            done.TabStop = true;
            done.TabIndex = 1;
            done.Location = new Point(Scale(264), Scale(146));
            done.Click += delegate { DialogResult = DialogResult.OK; };
            done.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Space) DialogResult = DialogResult.OK;
            };
            Controls.Add(done);
        }

        internal bool EnableAutoStart { get { return DialogResult == DialogResult.OK && _autoStart.Checked; } }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Enter) { DialogResult = DialogResult.OK; return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
