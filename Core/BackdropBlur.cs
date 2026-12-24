// File: Core/BackdropBlur.cs
// Namespace: LDD
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace LDD
{
    /// <summary>
    /// 小尺寸桌面缩略图的分离式盒式模糊。两次盒式滤波已经非常接近高斯，
    /// 但比逐像素高斯卷积快得多；只在主题/桌面版本变化时做一次，不进动画帧。
    /// 采用滑动窗口，单轴复杂度 O(w*h)，半径再大也不会把材质重建拖成慢帧。
    /// </summary>
    internal static class BackdropBlur
    {
        /// <summary>
        /// 岛背后样本的代表色。只统计中间区域（避开圆角外的桌面和阴影），
        /// 得到的是“这块桌面大概是什么颜色”，用来调玻璃底色——不是拿来做画面。
        /// </summary>
        internal static Color AverageColor(Bitmap source, out float luminance)
        {
            luminance = 0.5f;
            if (source == null || source.Width < 4 || source.Height < 4)
                return Color.FromArgb(30, 34, 42);
            try
            {
                Rectangle rect = new Rectangle(0, 0, source.Width, source.Height);
                BitmapData sd = source.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int stride = sd.Stride;
                    byte[] px = new byte[stride * source.Height];
                    Marshal.Copy(sd.Scan0, px, 0, px.Length);
                    int x0 = source.Width / 6, x1 = source.Width - x0;
                    int y0 = source.Height / 6, y1 = source.Height - y0;
                    long sr = 0, sg = 0, sb = 0, sl = 0;
                    int n = 0;
                    for (int y = y0; y < y1; y++)
                    {
                        int row = y * stride;
                        for (int x = x0; x < x1; x++)
                        {
                            int o = row + x * 4;
                            int b = px[o], g = px[o + 1], r = px[o + 2];
                            sr += r; sg += g; sb += b;
                            sl += (r * 299 + g * 587 + b * 114) / 1000;
                            n++;
                        }
                    }
                    if (n == 0) return Color.FromArgb(30, 34, 42);
                    luminance = (float)sl / (n * 255f);
                    return Color.FromArgb((int)(sr / n), (int)(sg / n), (int)(sb / n));
                }
                finally { source.UnlockBits(sd); }
            }
            catch { return Color.FromArgb(30, 34, 42); }
        }

        /// <summary>桌面缩略图的平均亮度（0–1），用于自动压低亮桌面上的材质叠加强度。</summary>
        internal static float AverageLuminance(Bitmap source)
        {
            if (source == null || source.Width < 2 || source.Height < 2) return 0.5f;
            try
            {
                Rectangle rect = new Rectangle(0, 0, source.Width, source.Height);
                BitmapData sd = source.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int stride = sd.Stride;
                    byte[] px = new byte[stride * source.Height];
                    Marshal.Copy(sd.Scan0, px, 0, px.Length);
                    long sum = 0; int count = 0;
                    // 每 4 个像素采一点即可；只用于材质透明度决策，不需要精确。
                    for (int y = 0; y < source.Height; y += 2)
                    {
                        int row = y * stride;
                        for (int x = 0; x < source.Width; x += 2)
                        {
                            int o = row + x * 4;
                            int b = px[o], g = px[o + 1], r = px[o + 2];
                            sum += (r * 299 + g * 587 + b * 114) / 1000;
                            count++;
                        }
                    }
                    return count > 0 ? (float)sum / (count * 255f) : 0.5f;
                }
                finally { source.UnlockBits(sd); }
            }
            catch { return 0.5f; }
        }

        /// <summary>
        /// 胶囊曲率透镜采样：把已经模糊的桌面缩略图按胶囊端部曲率重新采样。
        /// 端部横向压缩、上下边缘向中心收，配合轻微的 R/B 色散，让胶囊看起来
        /// 是一块有厚度的透镜，而不是把同一张模糊图横向平铺。
        /// 只在材质缓存重建时调用一次，输出尺寸固定 340×180，不进动画帧。
        /// </summary>
        internal static Bitmap CapsuleLens(Bitmap source, int outW, int outH, float strength)
        {
            if (source == null || source.Width < 2 || source.Height < 2 ||
                outW < 2 || outH < 2) return null;
            strength = strength < 0f ? 0f : (strength > 1f ? 1f : strength);
            int sw = source.Width, sh = source.Height;
            int ow = Math.Max(2, outW), oh = Math.Max(2, outH);
            Bitmap dst = new Bitmap(ow, oh, PixelFormat.Format32bppArgb);
            Rectangle sr = new Rectangle(0, 0, sw, sh);
            Rectangle dr = new Rectangle(0, 0, ow, oh);
            BitmapData sd = source.LockBits(sr, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData dd = dst.LockBits(dr, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int sstride = sd.Stride, dstride = dd.Stride;
                byte[] src = new byte[sstride * sh];
                byte[] outb = new byte[dstride * oh];
                Marshal.Copy(sd.Scan0, src, 0, src.Length);

                float cx = (ow - 1) * 0.5f;
                float cy = (oh - 1) * 0.5f;
                float hw = Math.Max(1f, ow * 0.5f);
                float hh = Math.Max(1f, oh * 0.5f);

                for (int y = 0; y < oh; y++)
                {
                    float ny = (y - cy) / hh;
                    float ay = Math.Abs(ny);
                    float rim = Clamp01((ay - 0.52f) / 0.48f);
                    int row = y * dstride;
                    for (int x = 0; x < ow; x++)
                    {
                        float nx = (x - cx) / hw;
                        float ax = Math.Abs(nx);
                        float end = Clamp01((ax - 0.48f) / 0.52f);

                        // 胶囊端部：横向采样点向中心压缩，边缘保留一圈拉伸的
                        // 玻璃，底下的字在端部会被“吸”进去，形成曲面张力。
                        float wx = nx * (1f + strength * (0.20f * ax * ax + 0.46f * end * end));
                        // 上下边缘：纵向也微微向内收，避免透镜像一块平板。
                        float wy = ny * (1f + strength * (0.10f * ay * ay + 0.24f * rim * rim));
                        // 端部上下弧形让纵向采样随横向偏移：胶囊两端不是直角。
                        wy += strength * 0.08f * nx * nx * ny;
                        // 桶形/胶囊曲面：上下行的横向采样也随纵向位置微弯，
                        // 底下的横排文字会在上下边缘产生明显的弧形收束。
                        wx += strength * (0.14f * nx * ny * ny + 0.10f * nx * nx * nx);

                        float sx = (wx * 0.5f + 0.5f) * (sw - 1);
                        float sy = (wy * 0.5f + 0.5f) * (sh - 1);
                        sx = sx < 0f ? 0f : (sx > sw - 1 ? sw - 1 : sx);
                        sy = sy < 0f ? 0f : (sy > sh - 1 ? sh - 1 : sy);

                        // 端部色散：R/B 各偏 1 个源像素以内，形成玻璃厚度，
                        // 但不会把文字边缘拆成明显的红蓝描边。
                        float ca = strength * 1.9f * end;
                        int o = row + x * 4;
                        outb[o] = Sample(src, sstride, sw, sh, sx - ca, sy, 0);
                        outb[o + 1] = Sample(src, sstride, sw, sh, sx, sy, 1);
                        outb[o + 2] = Sample(src, sstride, sw, sh, sx + ca, sy, 2);
                        outb[o + 3] = 255;
                    }
                }
                Marshal.Copy(outb, 0, dd.Scan0, outb.Length);
            }
            finally
            {
                source.UnlockBits(sd);
                dst.UnlockBits(dd);
            }
            return dst;
        }

        private static byte Sample(byte[] src, int stride, int w, int h,
            float x, float y, int channel)
        {
            x = x < 0f ? 0f : (x > w - 1 ? w - 1 : x);
            y = y < 0f ? 0f : (y > h - 1 ? h - 1 : y);
            int x0 = (int)x, y0 = (int)y;
            int x1 = x0 + 1 < w ? x0 + 1 : x0;
            int y1 = y0 + 1 < h ? y0 + 1 : y0;
            float fx = x - x0, fy = y - y0;
            int o00 = y0 * stride + x0 * 4 + channel;
            int o10 = y0 * stride + x1 * 4 + channel;
            int o01 = y1 * stride + x0 * 4 + channel;
            int o11 = y1 * stride + x1 * 4 + channel;
            float top = src[o00] + (src[o10] - src[o00]) * fx;
            float bot = src[o01] + (src[o11] - src[o01]) * fx;
            float v = top + (bot - top) * fy;
            return (byte)(v < 0f ? 0f : (v > 255f ? 255f : v));
        }

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

        internal static Bitmap BoxBlur(Bitmap source, int radius, int passes)
        {
            if (source == null) return null;
            Bitmap work = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(work))
            {
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImageUnscaled(source, 0, 0);
            }
            if (radius < 1 || passes < 1) return work;

            for (int p = 0; p < passes; p++)
            {
                Bitmap h = BlurAxis(work, radius, true);
                Bitmap v = BlurAxis(h, radius, false);
                h.Dispose();
                work.Dispose();
                work = v;
            }
            return work;
        }

        /// <summary>单轴滑动窗口盒式模糊；边界窗口自动缩短，避免边缘发暗。</summary>
        private static Bitmap BlurAxis(Bitmap source, int radius, bool horizontal)
        {
            int w = source.Width, h = source.Height;
            Bitmap dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            Rectangle rect = new Rectangle(0, 0, w, h);
            BitmapData sd = source.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData dd = dst.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = sd.Stride;
                byte[] src = new byte[stride * h];
                byte[] outb = new byte[stride * h];
                Marshal.Copy(sd.Scan0, src, 0, src.Length);

                if (horizontal)
                {
                    for (int y = 0; y < h; y++)
                    {
                        int row = y * stride;
                        int a = 0, r = 0, g = 0, b = 0;
                        int x0 = 0, x1 = Math.Min(w - 1, radius);
                        for (int k = x0; k <= x1; k++)
                        {
                            int o = row + k * 4;
                            b += src[o]; g += src[o + 1]; r += src[o + 2]; a += src[o + 3];
                        }
                        int count = x1 - x0 + 1;
                        for (int x = 0; x < w; x++)
                        {
                            int oo = row + x * 4;
                            outb[oo] = (byte)(b / count);
                            outb[oo + 1] = (byte)(g / count);
                            outb[oo + 2] = (byte)(r / count);
                            outb[oo + 3] = (byte)(a / count);

                            int add = x + radius + 1, rem = x - radius;
                            if (add < w)
                            {
                                int o = row + add * 4;
                                b += src[o]; g += src[o + 1]; r += src[o + 2]; a += src[o + 3];
                                count++;
                            }
                            if (rem >= 0)
                            {
                                int o = row + rem * 4;
                                b -= src[o]; g -= src[o + 1]; r -= src[o + 2]; a -= src[o + 3];
                                count--;
                            }
                        }
                    }
                }
                else
                {
                    for (int x = 0; x < w; x++)
                    {
                        int a = 0, r = 0, g = 0, b = 0;
                        int y0 = 0, y1 = Math.Min(h - 1, radius);
                        for (int k = y0; k <= y1; k++)
                        {
                            int o = k * stride + x * 4;
                            b += src[o]; g += src[o + 1]; r += src[o + 2]; a += src[o + 3];
                        }
                        int count = y1 - y0 + 1;
                        for (int y = 0; y < h; y++)
                        {
                            int oo = y * stride + x * 4;
                            outb[oo] = (byte)(b / count);
                            outb[oo + 1] = (byte)(g / count);
                            outb[oo + 2] = (byte)(r / count);
                            outb[oo + 3] = (byte)(a / count);

                            int add = y + radius + 1, rem = y - radius;
                            if (add < h)
                            {
                                int o = add * stride + x * 4;
                                b += src[o]; g += src[o + 1]; r += src[o + 2]; a += src[o + 3];
                                count++;
                            }
                            if (rem >= 0)
                            {
                                int o = rem * stride + x * 4;
                                b -= src[o]; g -= src[o + 1]; r -= src[o + 2]; a -= src[o + 3];
                                count--;
                            }
                        }
                    }
                }
                Marshal.Copy(outb, 0, dd.Scan0, outb.Length);
            }
            finally
            {
                source.UnlockBits(sd);
                dst.UnlockBits(dd);
            }
            return dst;
        }
    }
}
