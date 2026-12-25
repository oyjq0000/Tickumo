using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;

namespace ChinaClock
{
    // ============================ 应用图标 ============================
    // 刻豆 / Tickumo 品牌图标：橙色折角豆子，固定品牌色，与可调界面强调色独立。
    // make-ico.ps1 直接复用本类生成 EXE 图标，避免托盘与 EXE 的绘制实现分叉。
    internal static class AppIcon
    {
        // 托盘 100%~200% DPI 常用档（16/20/24/32）+ 窗体/Alt-Tab 大档（48/64）。
        // 每档按目标尺寸独立绘制而非大图缩放，小尺寸下笔画粗细单独适配（不糊不粘）。
        private static readonly int[] FrameSizes = { 16, 20, 24, 32, 48, 64 };

        // 共享单例：托盘 NotifyIcon 与各窗体 Form.Icon 复用。Form/NotifyIcon 均不
        // 拥有 Icon 的所有权（不会重复释放），常驻进程随进程回收，无需显式 Dispose
        public static readonly Icon Shared = Build();

        // 组装多尺寸 ICO 字节流（PNG 帧格式，Vista+ 全支持；内联供自测校验帧结构）
        public static byte[] BuildIcoBytes()
        {
            return BuildIcoBytes(FrameSizes);
        }

        // The export script supplies 128/256px frames as well; runtime uses six
        // small frames to keep the tray/window icon lightweight.
        public static byte[] BuildIcoBytes(int[] sizes)
        {
            List<byte[]> frames = new List<byte[]>();
            foreach (int s in sizes)
            {
                using (Bitmap b = new Bitmap(s, s))
                {
                    using (Graphics g = Graphics.FromImage(b)) DrawMark(g, s);
                    using (MemoryStream ps = new MemoryStream())
                    {
                        b.Save(ps, System.Drawing.Imaging.ImageFormat.Png);
                        frames.Add(ps.ToArray());
                    }
                }
            }
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write((ushort)0);                          // 保留位
                w.Write((ushort)1);                          // 类型：1=图标
                w.Write((ushort)frames.Count);               // 帧数
                int offset = 6 + 16 * frames.Count;          // 目录 + 各帧数据
                for (int i = 0; i < frames.Count; i++)
                {
                    int s = sizes[i];
                    w.Write((byte)(s >= 256 ? 0 : s));       // 宽（0=256）
                    w.Write((byte)(s >= 256 ? 0 : s));       // 高
                    w.Write((byte)0);                        // 调色板色数（PNG 帧填 0）
                    w.Write((byte)0);                        // 保留
                    w.Write((ushort)1);                      // 色平面数
                    w.Write((ushort)32);                     // 位深
                    w.Write((uint)frames[i].Length);         // 帧数据长度
                    w.Write((uint)offset);                   // 帧数据偏移
                    offset += frames[i].Length;
                }
                foreach (byte[] f in frames) w.Write(f);
                w.Flush();
                return ms.ToArray();
            }
        }

        private static Icon Build()
        {
            using (MemoryStream ms = new MemoryStream(BuildIcoBytes()))
                return new Icon(ms);
        }

        // Tickumo: orange folded-page bean on lavender. The 16/20px version
        // removes the arm/feet and enlarges the face so the tray stays legible.
        // Coordinates use a 128-unit canvas; docs/brand/*.svg share this geometry.
        public static void DrawMark(Graphics g, int size)
        {
            GraphicsState state = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.ScaleTransform(size / 128f, size / 128f);
                bool small = size <= 20;
                Color ink = Color.FromArgb(41, 29, 54);
                using (SolidBrush dark = new SolidBrush(ink))
                using (SolidBrush orange = new SolidBrush(Color.FromArgb(255, 107, 40)))
                using (SolidBrush lavender = new SolidBrush(Color.FromArgb(225, 214, 255)))
                using (SolidBrush yellow = new SolidBrush(Color.FromArgb(255, 233, 137)))
                using (Pen edge = new Pen(ink, small ? 5f : 3.6f))
                {
                    edge.LineJoin = LineJoin.Round;
                    edge.StartCap = LineCap.Round;
                    edge.EndCap = LineCap.Round;
                    using (GraphicsPath tile = RoundedPath(7f, 7f, 114f, 25f))
                        g.FillPath(lavender, tile);
                    if (!small)
                        using (GraphicsPath feet = FeetPath()) g.FillPath(dark, feet);
                    using (GraphicsPath body = small ? SmallBodyPath() : BodyPath())
                    {
                        g.FillPath(orange, body);
                        g.DrawPath(edge, body);
                    }
                    using (GraphicsPath fold = small ? SmallFoldPath() : FoldPath())
                    {
                        g.FillPath(yellow, fold);
                        g.DrawPath(edge, fold);
                    }
                    if (small) g.FillEllipse(dark, 43f, 58f, 10f, 15f);
                    else g.FillEllipse(dark, 46.5f, 57f, 9f, 14f);
                    using (GraphicsPath wink = small ? SmallWinkPath() : WinkPath())
                        g.FillPath(dark, wink);
                }
            }
            finally { g.Restore(state); }
        }

        private static GraphicsPath FeetPath()
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddBezier(33f, 97f, 32f, 102f, 27f, 107f, 30f, 110f);
            p.AddBezier(30f, 110f, 33f, 114f, 42f, 113f, 45f, 109f);
            p.AddLine(45f, 109f, 49f, 99f);
            p.CloseFigure();
            p.StartFigure();
            p.AddLine(66f, 97f, 67f, 105f);
            p.AddBezier(67f, 105f, 63f, 110f, 66f, 113f, 74f, 112f);
            p.AddBezier(74f, 112f, 83f, 112f, 85f, 108f, 79f, 105f);
            p.AddLine(79f, 105f, 77f, 94f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath BodyPath()
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddBezier(72f, 20f, 58f, 16f, 42f, 31f, 31f, 48f);
            p.AddBezier(31f, 48f, 21f, 62f, 15f, 78f, 20f, 91f);
            p.AddBezier(20f, 91f, 25f, 104f, 48f, 106f, 65f, 101f);
            p.AddBezier(65f, 101f, 80f, 97f, 91f, 88f, 96f, 77f);
            p.AddBezier(96f, 77f, 104f, 76f, 112f, 66f, 108f, 60f);
            p.AddBezier(108f, 60f, 104f, 53f, 99f, 57f, 96f, 64f);
            p.AddBezier(96f, 64f, 99f, 49f, 85f, 29f, 72f, 20f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath FoldPath()
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddBezier(72f, 20f, 72f, 30f, 69f, 38f, 75f, 42f);
            p.AddBezier(75f, 42f, 79f, 46f, 90f, 45f, 96f, 52f);
            p.AddBezier(96f, 52f, 92f, 39f, 82f, 26f, 72f, 20f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath WinkPath()
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddLine(66f, 61f, 79f, 57f);
            p.AddBezier(79f, 57f, 80f, 57f, 80f, 59f, 79f, 62f);
            p.AddBezier(79f, 62f, 78f, 68f, 69f, 69f, 69f, 63f);
            p.AddLine(69f, 63f, 66f, 64f);
            p.AddBezier(66f, 64f, 63f, 65f, 63f, 62f, 66f, 61f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath SmallBodyPath()
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddBezier(75f, 18f, 61f, 12f, 41f, 29f, 29f, 47f);
            p.AddBezier(29f, 47f, 18f, 63f, 14f, 82f, 23f, 97f);
            p.AddBezier(23f, 97f, 32f, 111f, 57f, 110f, 77f, 98f);
            p.AddBezier(77f, 98f, 98f, 85f, 107f, 62f, 98f, 47f);
            p.AddBezier(98f, 47f, 92f, 35f, 82f, 23f, 75f, 18f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath SmallFoldPath()
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddBezier(75f, 18f, 75f, 30f, 72f, 40f, 80f, 44f);
            p.AddBezier(80f, 44f, 86f, 48f, 95f, 47f, 101f, 57f);
            p.AddBezier(101f, 57f, 99f, 41f, 85f, 23f, 75f, 18f);
            p.CloseFigure();
            return p;
        }

        private static GraphicsPath SmallWinkPath()
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddLine(65f, 62f, 83f, 57f);
            p.AddLine(83f, 57f, 81f, 66f);
            p.AddBezier(81f, 66f, 79f, 72f, 68f, 71f, 69f, 64f);
            p.AddLine(69f, 64f, 65f, 66f);
            p.CloseFigure();
            return p;
        }

        // 浮点圆角路径。不用 UiDraw.RoundedPath（int 量化，面向 UI 缩放）：
        // 图标在 16/20px 下圆角不足 2px，int 取整会明显变形
        private static GraphicsPath RoundedPath(float x, float y, float w, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2f;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + w - d, d, d, 0, 90);
            p.AddArc(x, y + w - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
