using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ChinaClock
{
    internal static class LayeredNative
    {
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int Cx, Cy; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hWnd, IntPtr dstDc, ref POINT topPos,
            ref SIZE size, IntPtr srcDc, ref POINT srcPoint, int colorKey, ref BLENDFUNCTION blend, uint flags);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO info,
            uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")] private static extern void CopyMemory(
            IntPtr destination, IntPtr source, IntPtr length);

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public uint Size;
            public int Width, Height;
            public ushort Planes, BitCount;
            public uint Compression, SizeImage;
            public int XPelsPerMeter, YPelsPerMeter;
            public uint ColorsUsed, ColorsImportant;
        }

        // 固定尺寸的顶层 DIB 与内存 DC 只创建一次；每帧仅复制预乘 Alpha 像素。
        internal sealed class Surface : IDisposable
        {
            private readonly int _width, _height, _byteCount;
            private IntPtr _memory, _nativeBitmap, _oldBitmap, _bits;

            internal Surface(int width, int height)
            {
                if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException("width");
                _width = width;
                _height = height;
                _byteCount = checked(width * height * 4);
                IntPtr screen = GetDC(IntPtr.Zero);
                if (screen == IntPtr.Zero) throw new InvalidOperationException("Could not acquire the screen DC.");
                try
                {
                    _memory = CreateCompatibleDC(screen);
                    if (_memory == IntPtr.Zero) throw new InvalidOperationException("Could not create the layered memory DC.");
                    BITMAPINFO info = new BITMAPINFO
                    {
                        Size = 40,
                        Width = width,
                        Height = -height, // 顶向下，和 Bitmap.LockBits 的行顺序一致。
                        Planes = 1,
                        BitCount = 32,
                        Compression = 0,
                        SizeImage = (uint)_byteCount
                    };
                    _nativeBitmap = CreateDIBSection(screen, ref info, 0, out _bits, IntPtr.Zero, 0);
                    if (_nativeBitmap == IntPtr.Zero || _bits == IntPtr.Zero)
                        throw new InvalidOperationException("Could not create the layered DIB section.");
                    _oldBitmap = SelectObject(_memory, _nativeBitmap);
                    if (_oldBitmap == IntPtr.Zero || _oldBitmap == new IntPtr(-1))
                        throw new InvalidOperationException("Could not select the layered DIB section.");
                }
                catch { Dispose(); throw; }
                finally { ReleaseDC(IntPtr.Zero, screen); }
            }

            internal bool Matches(int width, int height) { return _width == width && _height == height; }

            internal bool Update(IntPtr handle, Bitmap bitmap, Point location)
            {
                if (_memory == IntPtr.Zero) throw new ObjectDisposedException("LayeredNative.Surface");
                if (!Matches(bitmap.Width, bitmap.Height)) throw new ArgumentException("Bitmap size does not match the DIB surface.");
                Rectangle bounds = new Rectangle(0, 0, _width, _height);
                BitmapData data = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    int rowBytes = checked(_width * 4);
                    if (data.Stride == rowBytes)
                    {
                        CopyMemory(_bits, data.Scan0, new IntPtr(_byteCount));
                    }
                    else
                    {
                        IntPtr source = data.Scan0;
                        IntPtr target = _bits;
                        for (int y = 0; y < _height; y++)
                        {
                            CopyMemory(target, source, new IntPtr(rowBytes));
                            source = IntPtr.Add(source, data.Stride);
                            target = IntPtr.Add(target, rowBytes);
                        }
                    }
                }
                finally { bitmap.UnlockBits(data); }

                return Present(handle, location, 255);
            }

            // 借用 DIB 像素，不再分配或拷贝第二份透明位图。视图须先于 Surface 释放。
            internal Graphics OpenGraphics() { return Graphics.FromHdc(_memory); }

            internal Bitmap OpenFrame(PixelFormat format)
            {
                return new Bitmap(_width, _height, _width * 4, format, _bits);
            }

            internal bool Present(IntPtr handle, Point location, byte opacity)
            {
                POINT top = new POINT { X = location.X, Y = location.Y };
                POINT sourcePoint = new POINT { X = 0, Y = 0 };
                SIZE size = new SIZE { Cx = _width, Cy = _height };
                BLENDFUNCTION blend = new BLENDFUNCTION
                {
                    BlendOp = 0,
                    BlendFlags = 0,
                    SourceConstantAlpha = opacity,
                    AlphaFormat = 1
                };
                return UpdateLayeredWindow(handle, IntPtr.Zero, ref top, ref size,
                    _memory, ref sourcePoint, 0, ref blend, 2);
            }

            public void Dispose()
            {
                if (_memory != IntPtr.Zero && _oldBitmap != IntPtr.Zero && _oldBitmap != new IntPtr(-1))
                    SelectObject(_memory, _oldBitmap);
                if (_nativeBitmap != IntPtr.Zero) DeleteObject(_nativeBitmap);
                if (_memory != IntPtr.Zero) DeleteDC(_memory);
                _bits = _nativeBitmap = _oldBitmap = _memory = IntPtr.Zero;
            }
        }
    }
}
