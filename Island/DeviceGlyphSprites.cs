// File: Island/DeviceGlyphSprites.cs
// ui200：实拍产品照片抠图烘焙设备图标精灵表播放器。
// 素材由 F:/LDD/render3d/photo_icons.py 从 15 类产品实拍抠图离线烘焙（保留真实光线/色泽/材质）：
//   每类 120 帧 × 144px，15 列 × 8 行 = 2160×1152 PNG；
//   另有 off（断开灰蓝静默）与 low（低电琥珀光晕）两条 15 格图集。
// 运行时按 now 映射到帧号，用 GDI+ 高质量双三次缩放绘制，支持 LRU 缓存（最多 6 张）。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;

namespace LDD
{
    internal static class DeviceGlyphSprites
    {
        public const int Frames = 120;
        public const int Cols = 15;
        public const int Rows = 8;
        public const int Cell = 144;
        public const int CycleMs = 3600;

        private static readonly string[] Order =
        {
            "tws", "headphone", "speaker", "phone", "gamepad", "printer", "network",
            "keyboard", "mouse", "watch", "storage", "camera", "usb", "hub", "generic"
        };

        // 与 Order 对齐的“英雄帧”索引（t × 120）：用于静态快照/徽标，避免停在中途相位。
        private static readonly int[] HeroFrames =
        {
            60, 60, 30, 55, 35, 45, 30, 60, 60, 30, 60, 45, 60, 60, 30
        };

        private static readonly Dictionary<string, int> IndexMap = BuildIndexMap();
        private static readonly Dictionary<string, int> HeroMap = BuildHeroMap();

        private sealed class SheetEntry
        {
            public Bitmap Bitmap;
            public long Used;
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, SheetEntry> Cache = new Dictionary<string, SheetEntry>();
        private static Bitmap _offStrip;
        private static Bitmap _lowStrip;
        private static bool _offTried, _lowTried;
        private static long _tick;
        private const int MaxSheets = 6;

        private static Dictionary<string, int> BuildIndexMap()
        {
            var m = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Order.Length; i++) m[Order[i]] = i;
            return m;
        }

        private static Dictionary<string, int> BuildHeroMap()
        {
            var m = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Order.Length; i++) m[Order[i]] = HeroFrames[i];
            return m;
        }

        private static string NormalizeGlyph(string raw)
        {
            string k = (raw ?? "").Trim().ToLowerInvariant();
            switch (k)
            {
                case "earbuds":
                case "airpods":
                case "earphone": return "tws";
                case "headset": return "headphone";
                case "smartwatch": return "watch";
                case "ssd":
                case "drive":
                case "disk": return "storage";
                case "floppy": return "usb";
                case "dock": return "hub";
                case "networkprinter": return "network";
                case "bluetooth":
                case "unknown": return "generic";
            }
            return IndexMap.ContainsKey(k) ? k : "generic";
        }

        private static Bitmap LoadPngResource(string resourceName)
        {
            try
            {
                Assembly asm = typeof(DeviceGlyphSprites).Assembly;
                using (Stream s = asm.GetManifestResourceStream(resourceName))
                {
                    if (s == null) return null;
                    using (var tmp = new Bitmap(s))
                    {
                        int w = tmp.Width, h = tmp.Height;
                        return tmp.Clone(new Rectangle(0, 0, w, h), PixelFormat.Format32bppPArgb);
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        private static Bitmap GetOffStrip()
        {
            if (!_offTried)
            {
                _offTried = true;
                _offStrip = LoadPngResource("LDD.glyphs.off.png");
            }
            return _offStrip;
        }

        private static Bitmap GetLowStrip()
        {
            if (!_lowTried)
            {
                _lowTried = true;
                _lowStrip = LoadPngResource("LDD.glyphs.low.png");
            }
            return _lowStrip;
        }

        private static Bitmap AcquireSheet(string key)
        {
            if (Cache.TryGetValue(key, out var hit))
            {
                hit.Used = ++_tick;
                return hit.Bitmap;
            }
            Bitmap bmp = LoadPngResource("LDD.glyphs." + key + ".png");
            if (bmp == null) return null;
            if (Cache.Count >= MaxSheets)
            {
                string victim = null;
                long oldest = long.MaxValue;
                foreach (var kv in Cache)
                {
                    if (kv.Value.Used < oldest) { oldest = kv.Value.Used; victim = kv.Key; }
                }
                if (victim != null)
                {
                    try { Cache[victim].Bitmap.Dispose(); } catch { }
                    Cache.Remove(victim);
                }
            }
            Cache[key] = new SheetEntry { Bitmap = bmp, Used = ++_tick };
            return bmp;
        }

        private static void DrawRegion(Graphics g, Bitmap bmp, Rectangle src, RectangleF box)
        {
            float side = Math.Min(box.Width, box.Height);
            if (side <= 0.01f) return;
            float dx = box.X + (box.Width - side) * 0.5f;
            float dy = box.Y + (box.Height - side) * 0.5f;
            const float overscan = 0.06f; // 实拍像素图标留 11px 安全边，6% 轻微放大填满 76/40 槽位
            float pad = side * overscan;
            var dest = new RectangleF(dx - pad, dy - pad, side + pad * 2, side + pad * 2);

            GraphicsState st = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                using (var ia = new ImageAttributes())
                {
                    ia.SetWrapMode(WrapMode.TileFlipXY);
                    PointF[] destPts =
                    {
                        new PointF(dest.Left, dest.Top),
                        new PointF(dest.Right, dest.Top),
                        new PointF(dest.Left, dest.Bottom)
                    };
                    g.DrawImage(bmp, destPts, new RectangleF(src.X, src.Y, src.Width, src.Height), GraphicsUnit.Pixel, ia);
                }
            }
            finally
            {
                g.Restore(st);
            }
        }

        /// <summary>
        /// 在 36×36 设计坐标里绘制设备图标。返回 false 时调用方可回退到 ui197 矢量绘制。
        /// </summary>
        public static bool Draw(Graphics g, RectangleF box, DeviceItem d, long now, bool staticBuild)
        {
            if (g == null || d == null) return false;
            string key = d.Aggregate ? "hub" : NormalizeGlyph(d.Glyph);
            if (!IndexMap.TryGetValue(key, out int idx)) idx = IndexMap["generic"];

            try
            {
                lock (Gate)
                {
                    bool off = !d.Connected;
                    bool low = !off && d.LowBattery;
                    if (off || low)
                    {
                        Bitmap strip = off ? GetOffStrip() : GetLowStrip();
                        if (strip == null) return false;
                        var srcRect = new Rectangle(idx * Cell, 0, Cell, Cell);
                        DrawRegion(g, strip, srcRect, box);
                        return true;
                    }

                    Bitmap sheet = AcquireSheet(key);
                    if (sheet == null) return false;
                    int frame;
                    if (staticBuild)
                    {
                        frame = HeroMap.TryGetValue(key, out int hf) ? hf : 60;
                    }
                    else
                    {
                        long ms = now % CycleMs;
                        if (ms < 0) ms += CycleMs;
                        frame = (int)(ms * Frames / CycleMs) % Frames;
                    }
                    int col = frame % Cols;
                    int row = frame / Cols;
                    if (row >= Rows) row = row % Rows;
                    var src = new Rectangle(col * Cell, row * Cell, Cell, Cell);
                    DrawRegion(g, sheet, src, box);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}