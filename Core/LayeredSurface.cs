// File: Core/LayeredSurface.cs
// 固定尺寸的分层动画画布：DIB 像素由 GDI+ 直接绘制，UpdateLayeredWindow 复用同一个
// memory DC / HBITMAP，不再像旧实现那样每帧 GetHbitmap + CreateCompatibleDC。
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace LDD
{
    internal sealed class LayeredSurface : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi,
            uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

        private readonly IntPtr _screenDc;
        private readonly IntPtr _memDc;
        private readonly IntPtr _dib;
        private readonly IntPtr _oldBitmap;
        private IntPtr _dstPtr, _sizePtr, _srcPtr, _blendPtr, _dirtyPtr;
        private bool _hasCommitted;
        private bool _firstOkLogged;
        private bool _indirectOk = true;
        private bool _disposed;
        private Graphics _graphics;

        internal Bitmap Bitmap { get; }
        internal int Width { get; }
        internal int Height { get; }
        internal bool UsesDirtyCommit { get; private set; }
        internal bool LastCommitOk { get; private set; }
        internal int CommitAttempts { get; private set; }
        internal int LastCommitError { get; private set; }
        internal int WindowResyncs { get; private set; }

        /// <summary>合成器重启后下一帧必须整面重提，不能走 dirty 增量。</summary>
        internal void InvalidateWindowSync()
        {
            _hasCommitted = false;
            _indirectOk = true;
        }

        /// <summary>
        /// 固定 DIB 上只创建一次 Graphics，后续由 IslandForm.BeginLayerDraw 复用；
        /// 避免静态 30/60fps 时反复 Graphics.FromImage 产生托管分配。
        /// </summary>
        internal Graphics Graphics
        {
            get
            {
                if (_disposed) return null;
                if (_graphics == null) _graphics = System.Drawing.Graphics.FromImage(Bitmap);
                return _graphics;
            }
        }

        internal LayeredSurface(int width, int height)
        {
            Width = Math.Max(1, width);
            Height = Math.Max(1, height);

            _screenDc = Nat.GetDC(IntPtr.Zero);
            if (_screenDc == IntPtr.Zero) throw new InvalidOperationException("GetDC failed");
            _memDc = Nat.CreateCompatibleDC(_screenDc);
            if (_memDc == IntPtr.Zero) throw new InvalidOperationException("CreateCompatibleDC failed");

            var bmi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = Width,
                biHeight = -Height,          // top-down，和 GDI+ Bitmap 行序一致
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,           // BI_RGB
                biSizeImage = (uint)(Width * Height * 4)
            };
            IntPtr bits;
            _dib = CreateDIBSection(_screenDc, ref bmi, 0, out bits, IntPtr.Zero, 0);
            if (_dib == IntPtr.Zero || bits == IntPtr.Zero) throw new InvalidOperationException("CreateDIBSection failed");
            _oldBitmap = Nat.SelectObject(_memDc, _dib);
            Bitmap = new Bitmap(Width, Height, Width * 4, PixelFormat.Format32bppPArgb, bits);
            // CreateDIBSection 的内存不保证清零。首帧只要有一次提交失败或重绘
            // 没覆盖全画布，未初始化的像素就会以不透明黑色整块贴到桌面上
            // （150% 缩放下画布 622×1001 时最明显）。这里先把整面刷成透明。
            try
            {
                using (var g = System.Drawing.Graphics.FromImage(Bitmap))
                    g.Clear(Color.Transparent);
            }
            catch { }
        }

        internal bool Commit(IntPtr hwnd, int x, int y)
        {
            return Commit(hwnd, x, y, Rectangle.Empty);
        }

        /// <summary>
        /// dirty 为空或首次提交时走整面 UpdateLayeredWindow；否则用
        /// UpdateLayeredWindowIndirect 只提交变化的源区域，降低 DWM/GPU 合成带宽。
        /// </summary>
        internal bool Commit(IntPtr hwnd, int x, int y, Rectangle dirty)
        {
            if (_disposed) return false;
            CommitAttempts++;
            bool useDirty = _indirectOk && _hasCommitted &&
                            !dirty.IsEmpty && dirty.Width > 0 && dirty.Height > 0 &&
                            dirty.Left >= 0 && dirty.Top >= 0 &&
                            dirty.Right <= Width && dirty.Bottom <= Height &&
                            (dirty.Width < Width * 0.96 || dirty.Height < Height * 0.96);

            if (!useDirty)
                return CommitFull(hwnd, x, y);

            try
            {
                EnsureBuffers();
                var dst = new Nat.POINT(x, y);
                var size = new Nat.SIZE(Width, Height);
                var src = new Nat.POINT(0, 0);
                var blend = new Nat.BLENDFUNCTION
                {
                    BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1
                };
                var rc = new Nat.RECT
                {
                    Left = dirty.Left, Top = dirty.Top, Right = dirty.Right, Bottom = dirty.Bottom
                };
                Marshal.StructureToPtr(dst, _dstPtr, false);
                Marshal.StructureToPtr(size, _sizePtr, false);
                Marshal.StructureToPtr(src, _srcPtr, false);
                Marshal.StructureToPtr(blend, _blendPtr, false);
                Marshal.StructureToPtr(rc, _dirtyPtr, false);

                var info = new Nat.UPDATELAYEREDWINDOWINFO
                {
                    cbSize = (uint)Marshal.SizeOf<Nat.UPDATELAYEREDWINDOWINFO>(),
                    hdcDst = _screenDc,
                    pptDst = _dstPtr,
                    psize = _sizePtr,
                    hdcSrc = _memDc,
                    pptSrc = _srcPtr,
                    crKey = 0,
                    pblend = _blendPtr,
                    dwFlags = 2,
                    prcDirty = _dirtyPtr
                };
                if (Nat.UpdateLayeredWindowIndirect(hwnd, ref info))
                {
                    UsesDirtyCommit = true;
                    LastCommitOk = true;
                    return true;
                }
            }
            catch { }

            // 极少数旧驱动/远程桌面不支持 Indirect，退回整面提交，画面优先。
            _indirectOk = false;
            return CommitFull(hwnd, x, y);
        }

        private bool CommitFull(IntPtr hwnd, int x, int y)
        {
            // 旧实现在窗口不可见时直接跳过提交，理由是“DWM 不接受分层参数”。
            // 实测那是错的：跳过提交的结果是 ShowWindow 时窗口没有任何像素，
            // DWM 只能画窗口背景色，于是启动时露出 622×585 的整块不透明黑
            // （正是用户报的“刚启动出现一块黑的”，持续 0.8–3 秒）。
            // UpdateLayeredWindow 对尚未显示的窗口本身是合法的，这里照常提交；
            // 万一真的返回 87，下面的重试和后续帧也会接管，不会更糟。

            var dst = new Nat.POINT(x, y);
            var size = new Nat.SIZE(Width, Height);
            var src = new Nat.POINT(0, 0);
            var blend = new Nat.BLENDFUNCTION
            {
                BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1
            };

            // 分层窗口的真实几何必须和 DIB 尺寸对齐。外部壳层/窗口动效
            // 偶尔会把窗口改高或改窄，此时直接 UpdateLayeredWindow 会拿到
            // ERROR_INVALID_PARAMETER(87)，屏幕就停在上一帧。这里先自己
            // 把窗口拉回目标几何；如果仍被外部拦住，就按真实窗口尺寸裁剪
            // 提交，至少保证画面继续前进，绝不留在旧帧。
            if (SyncWindow(hwnd, x, y))
            {
                var wr = new Nat.RECT();
                if (Nat.GetWindowRect(hwnd, out wr))
                {
                    int ww = wr.Right - wr.Left, wh = wr.Bottom - wr.Top;
                    if (ww > 0 && wh > 0)
                        size = new Nat.SIZE(Math.Min(ww, Width), Math.Min(wh, Height));
                }
            }

            bool ok = Nat.UpdateLayeredWindow(hwnd, _screenDc, ref dst, ref size,
                _memDc, ref src, 0, ref blend, 2);
            LastCommitError = ok ? 0 : Marshal.GetLastWin32Error();

            // 87 常见于“刚 Show/刚换尺寸”的时序：再同步一次后用完整尺寸重试。
            if (!ok && LastCommitError == 87)
            {
                SyncWindow(hwnd, x, y);
                var full = new Nat.SIZE(Width, Height);
                ok = Nat.UpdateLayeredWindow(hwnd, _screenDc, ref dst, ref full,
                    _memDc, ref src, 0, ref blend, 2);
                LastCommitError = ok ? 0 : Marshal.GetLastWin32Error();
            }

            if (ok) _hasCommitted = true;
            LastCommitOk = ok;
            if (ok && !_firstOkLogged)
            {
                _firstOkLogged = true;
                Log.I("分层首帧提交成功 " + Width + "x" + Height + " @" + x + "," + y);
            }
            // 首次 Show 之前/刚 Show 的 87 是 DWM 还没接受分层参数，
            // 下一帧会恢复；只有进入稳态后的失败才值得记日志。
            if (!ok && _hasCommitted)
                Log.E("UpdateLayeredWindow 失败：" + LastCommitError);
            return ok;
        }

        /// <summary>把窗口位置/尺寸拉回分层画布；返回是否发生过重同步。</summary>
        private bool SyncWindow(IntPtr hwnd, int x, int y)
        {
            var wr = new Nat.RECT();
            if (!Nat.GetWindowRect(hwnd, out wr)) return false;
            int ww = wr.Right - wr.Left, wh = wr.Bottom - wr.Top;
            if (ww == Width && wh == Height && wr.Left == x && wr.Top == y) return false;
            WindowResyncs++;
            Nat.SetWindowPos(hwnd, IntPtr.Zero, x, y, Width, Height,
                Nat.SWP_NOZORDER | Nat.SWP_NOACTIVATE);
            return true;
        }

        private void EnsureBuffers()
        {
            if (_dstPtr != IntPtr.Zero) return;
            _dstPtr = Marshal.AllocHGlobal(Marshal.SizeOf<Nat.POINT>());
            _sizePtr = Marshal.AllocHGlobal(Marshal.SizeOf<Nat.SIZE>());
            _srcPtr = Marshal.AllocHGlobal(Marshal.SizeOf<Nat.POINT>());
            _blendPtr = Marshal.AllocHGlobal(Marshal.SizeOf<Nat.BLENDFUNCTION>());
            _dirtyPtr = Marshal.AllocHGlobal(Marshal.SizeOf<Nat.RECT>());
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _graphics?.Dispose(); } catch { }
            try { Bitmap?.Dispose(); } catch { }
            try { if (_dstPtr != IntPtr.Zero) Marshal.FreeHGlobal(_dstPtr); } catch { }
            try { if (_sizePtr != IntPtr.Zero) Marshal.FreeHGlobal(_sizePtr); } catch { }
            try { if (_srcPtr != IntPtr.Zero) Marshal.FreeHGlobal(_srcPtr); } catch { }
            try { if (_blendPtr != IntPtr.Zero) Marshal.FreeHGlobal(_blendPtr); } catch { }
            try { if (_dirtyPtr != IntPtr.Zero) Marshal.FreeHGlobal(_dirtyPtr); } catch { }
            try { if (_oldBitmap != IntPtr.Zero) Nat.SelectObject(_memDc, _oldBitmap); } catch { }
            try { if (_dib != IntPtr.Zero) Nat.DeleteObject(_dib); } catch { }
            try { if (_memDc != IntPtr.Zero) Nat.DeleteDC(_memDc); } catch { }
            try { if (_screenDc != IntPtr.Zero) Nat.ReleaseDC(IntPtr.Zero, _screenDc); } catch { }
        }
    }
}
