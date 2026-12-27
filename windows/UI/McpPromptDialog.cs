using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace ChinaClock
{
    internal sealed class McpPromptDialog : ThemedDialog
    {
        private readonly TextBox _prompt;
        private readonly Label _status;

        internal McpPromptDialog(string bridge, string dataDir) : base("MCP 接入 · 预览提示词", 524, 356)
        {
            int pad = Scale(20), width = ClientSize.Width - 2 * pad;
            bool installed = File.Exists(bridge);
            Controls.Add(new Label {
                Text = installed ? "接入后，AI 客户端可读写本地日程。请只发给可信的客户端。"
                    : "缺少 ChinaClockMcpBridge.exe，请先将它放到刻豆程序目录。",
                Font = _fText, ForeColor = installed ? P.Sub : P.Red,
                Bounds = new Rectangle(pad, Scale(46), width, Scale(25)), UseMnemonic = false
            });

            _prompt = new TextBox {
                Multiline = true, ReadOnly = true, WordWrap = true,
                AccessibleName = "MCP 接入提示词", Text = SettingsForm.McpSetupPrompt(bridge, dataDir)
            };
            var box = NewTextWrap(_prompt, width, Scale(222));
            box.Location = new Point(pad, Scale(74));
            _prompt.Bounds = Rectangle.Inflate(box.ClientRectangle, -Scale(12), -Scale(10));
            Controls.Add(box);

            var close = NewBtn("关闭", 72, false);
            close.Location = new Point(ClientSize.Width - pad - close.Width, Scale(310));
            close.Click += delegate { Close(); };
            var copy = NewBtn("复制提示词", 108, true);
            copy.TabStop = close.TabStop = true;
            copy.Location = new Point(close.Left - Scale(10) - copy.Width, close.Top);
            copy.Click += delegate { CopyPrompt(Clipboard.SetText); };
            _status = new Label {
                Font = _fSub, TextAlign = ContentAlignment.MiddleLeft,
                Bounds = new Rectangle(pad, copy.Top, copy.Left - pad - Scale(8), copy.Height)
            };
            Controls.AddRange(new Control[] { copy, close, _status });
            Shown += delegate
            {
                int lines = _prompt.GetLineFromCharIndex(_prompt.TextLength) + 1;
                if (lines * _prompt.Font.Height > _prompt.ClientSize.Height) _prompt.ScrollBars = ScrollBars.Vertical;
                copy.Focus();
            };
        }

        internal void CopyPrompt(Action<string> copy)
        {
            try
            {
                copy(_prompt.Text);
                _status.ForeColor = P.Sub;
                _status.Text = "已复制，请粘贴到 AI 客户端";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                _prompt.Focus();
                _prompt.SelectAll();
                _status.ForeColor = P.Red;
                _status.Text = "剪贴板被占用，请按 Ctrl+C 复制";
            }
        }
    }
}
