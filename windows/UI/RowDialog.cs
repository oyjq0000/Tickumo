using System;
using System.Drawing;
using System.Windows.Forms;

namespace ChinaClock
{
    // 行式设置弹窗：标题栏下面是一块可滚动的行式面板，行高、边距和控件都和设置页一致
    //（共用 RowSheet）。从设置页挪进弹窗的低频设置都从这个骨架派生。
    internal abstract class RowDialog : ThemedDialog
    {
        protected readonly DbPanel Content;
        protected readonly RowSheet _sheet;
        protected bool _building;   // 构建期间抑制即时保存

        protected RowDialog(string title, int width, int height) : base(title, width, height)
        {
            ShowInTaskbar = false;
            Font page = RegFont(new Font("Microsoft YaHei UI", 11.5F, FontStyle.Bold));
            Font rowTitle = RegFont(new Font("Microsoft YaHei UI", 9.5F));
            Content = new DbPanel();
            // 与设置窗的内容区一致：避开外框描边，底部给圆角留 10px。
            Content.Bounds = Rectangle.FromLTRB(Scale(1), Scale(48) + 1, ClientSize.Width - Scale(1), ClientSize.Height - Scale(10));
            Controls.Add(Content);
            _sheet = new RowSheet(Content, P, Scale, page, rowTitle, _fSub, _fBtn, Apply);
            _sheet.RowY = Scale(16); // 不带页标题的弹窗：第一行离标题栏 16px
        }

        protected abstract void Apply();

        // 行布局与控件工厂都在 RowSheet 里，这里转发，弹窗代码只管排什么。
        protected Label AddRow(string title, string desc, Control right, bool danger) { return _sheet.AddRow(title, desc, right, danger); }
        protected void AddRowFull(string title, string desc, Control right) { _sheet.AddRowFull(title, desc, right); }
        protected CheckBox NewCheck(bool val) { return _sheet.NewCheck(val); }
        protected ComboBox NewCombo(int w, int selIdx, object[] items) { return _sheet.NewCombo(w, selIdx, items); }
        protected RoundButton NewButton(string text, int w, bool primary) { return _sheet.NewButton(text, w, primary); }

        // 清空面板重新排一遍（「重新扫描」这类需要整块刷新的操作用）。
        protected void ClearSheet()
        {
            while (Content.Controls.Count > 0)
            {
                Control old = Content.Controls[0];
                Content.Controls.RemoveAt(0);
                old.Dispose();
            }
            _sheet.RowY = Scale(16);
        }

        // 滚轮消息发给焦点控件：把焦点交给内容面板，弹窗一打开滚轮就能滚动。
        protected void FinishSheet()
        {
            _sheet.AddTail();
            Content.Select();
        }
    }
}
