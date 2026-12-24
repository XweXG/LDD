// File: Core/RenderScratch.cs
// 多卡 morph 的可复用离屏画布：材质层和正文层各只创建一次 Graphics，
// 动画期间按容量复用，不再每次切卡/改高都 new 两张 Bitmap + 两个 Graphics。
// 绘制缓冲按 64px 向上取整，容量只增不减；实际有效区域仍由调用方用
// lw/lh 作为源矩形裁切，避免把容量边缘画进最终合成。
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace LDD
{
    internal sealed class RenderScratch : IDisposable
    {
        private Bitmap _material;
        private Bitmap _foreground;
        private Graphics _materialG;
        private Graphics _foregroundG;
        private bool _disposed;

        internal int Width { get; private set; }
        internal int Height { get; private set; }

        internal Bitmap Material => _material;
        internal Bitmap Foreground => _foreground;

        internal RenderScratch(int capacityWidth, int capacityHeight)
        {
            EnsureCapacity(Math.Max(60, capacityWidth), Math.Max(18, capacityHeight));
        }

        internal void Ensure(int width, int height)
        {
            width = Math.Max(60, width);
            height = Math.Max(18, height);
            EnsureCapacity(width, height);
            Width = width;
            Height = height;
        }

        private void EnsureCapacity(int width, int height)
        {
            int cw = RoundUp(width, 64);
            int ch = RoundUp(height, 64);
            if (_material != null && _material.Width >= cw && _material.Height >= ch)
                return;

            try { _materialG?.Dispose(); } catch { }
            try { _foregroundG?.Dispose(); } catch { }
            try { _material?.Dispose(); } catch { }
            try { _foreground?.Dispose(); } catch { }
            _materialG = null;
            _foregroundG = null;
            _material = new Bitmap(cw, ch, PixelFormat.Format32bppPArgb);
            _foreground = new Bitmap(cw, ch, PixelFormat.Format32bppPArgb);
            _materialG = Graphics.FromImage(_material);
            _foregroundG = Graphics.FromImage(_foreground);
        }

        internal Graphics BeginMaterial()
        {
            return Begin(_materialG);
        }

        internal Graphics BeginForeground()
        {
            return Begin(_foregroundG);
        }

        private static Graphics Begin(Graphics g)
        {
            if (g == null) return null;
            g.ResetTransform();
            g.ResetClip();
            g.CompositingMode = CompositingMode.SourceOver;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            return g;
        }

        private static int RoundUp(int value, int unit)
        {
            return Math.Max(unit, ((value + unit - 1) / unit) * unit);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _materialG?.Dispose(); } catch { }
            try { _foregroundG?.Dispose(); } catch { }
            try { _material?.Dispose(); } catch { }
            try { _foreground?.Dispose(); } catch { }
            _materialG = null;
            _foregroundG = null;
            _material = null;
            _foreground = null;
        }
    }
}
