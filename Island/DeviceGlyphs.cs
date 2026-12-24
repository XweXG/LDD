// File: Island/DeviceGlyphs.cs
// Namespace: LDD
using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace LDD
{
    /// <summary>
    /// ui197：设备连接中心 · “Porcelain Motion” 视觉系统。
    /// 设计坐标 36×36，全部为原创 GDI+ 矢量绘制，不使用 emoji / 首字母 / 系统字体剪贴画。
    /// 与 ui196 的关键区别：
    ///   1. 彻底移除图标下方的彩色方块/玻璃砖底托，设备本体独立悬浮在卡片上；
    ///   2. 每个设备拥有独立且长期循环的专属动作（耳机开盖+耳塞 360° 立体旋转、手柄摇杆画圈+按键连按、
    ///      打印机吐纸、音箱振膜+声波、手机唤醒+通知滑入、手表活动环合拢、键鼠/存储/相机/USB 各自不同）；
    ///   3. 统一“白瓷高光 + 深色玻璃细节 + 类别色指示光”的材质语言，无描边贴纸感；
    ///   4. 静态快照/空闲徽标落在一张构图完整的英雄帧上，不再出现“刚出现就停住”的僵硬图。
    /// </summary>
    internal static class DeviceGlyphs
    {
        public static Color Accent(DeviceItem d)
        {
            if (d != null && !d.Connected) return Color.FromArgb(150, 160, 176);
            if (d != null && d.LowBattery) return Color.FromArgb(255, 176, 84);
            switch ((d?.Category ?? "").ToLowerInvariant())
            {
                case "audio": return Color.FromArgb(92, 214, 255);
                case "phone": return Color.FromArgb(122, 196, 255);
                case "gamepad": return Color.FromArgb(255, 150, 206);
                case "printer":
                case "networkprinter": return Color.FromArgb(126, 232, 190);
                case "input": return Color.FromArgb(172, 190, 255);
                case "wearable": return Color.FromArgb(255, 196, 120);
                case "storage": return Color.FromArgb(144, 224, 150);
                default: return Color.FromArgb(166, 212, 255);
            }
        }

        public static string CategoryLabel(DeviceItem d)
        {
            if (d == null) return "设备";
            bool disc = !d.Connected;
            if (d.Aggregate) return disc ? "批量断开" : "批量接入";
            switch ((d.Category ?? "").ToLowerInvariant())
            {
                case "audio": return disc ? "音频设备已断开" : (d.EventKind == "lowbattery" ? "耳机电量低" : "音频设备已连接");
                case "phone": return disc ? "手机已断开" : "手机已连接";
                case "gamepad": return disc ? "手柄已断开" : "游戏手柄已连接";
                case "printer": return disc ? "打印机已断开" : "打印机已连接";
                case "networkprinter": return disc ? "网络打印机脱机" : "网络打印机在线";
                case "input": return disc ? "输入设备已断开" : "输入设备已连接";
                case "wearable": return disc ? "穿戴设备已断开" : "穿戴设备已连接";
                case "storage": return disc ? "外部存储已移除" : "外部存储已接入";
                default: return disc ? "设备已断开" : "新设备已连接";
            }
        }

        /// <summary>每个图形各自的循环时长（毫秒）。持续轮询期间动画循环播放，不在一秒后僵死。</summary>
        public static double CycleMs(string glyph)
        {
            switch ((glyph ?? "").ToLowerInvariant())
            {
                case "tws": return 3000;
                case "headphone": return 2800;
                case "speaker": return 2400;
                case "phone": return 2800;
                case "gamepad": return 3000;
                case "printer":
                case "network": return 3000;
                case "keyboard": return 2400;
                case "mouse": return 2400;
                case "watch": return 2800;
                case "storage": return 2400;
                case "camera": return 2600;
                case "usb": return 2400;
                case "hub": return 2800;
                default: return 2600;
            }
        }

        public static void DrawTile(Graphics g, RectangleF box, DeviceItem d, long now, bool staticBuild = false)
        {
            if (g == null || d == null) return;
            float scale = Math.Min(box.Width, box.Height) / 36f;
            if (scale <= 0.01f) return;
            GraphicsState st = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.TranslateTransform(box.X, box.Y);
                g.ScaleTransform(scale, scale);
                DrawTileCore(g, d, now, staticBuild);
            }
            finally { g.Restore(st); }
        }

        // ───────────────────────── 基础数学 / 颜色 ─────────────────────────
        private static double Clamp01(double v) => v < 0 ? 0 : (v > 1 ? 1 : v);
        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
        private static double Smooth(double a, double b, double x)
        {
            if (b <= a) return x >= b ? 1 : 0;
            double t = Clamp01((x - a) / (b - a));
            return t * t * (3 - 2 * t);
        }
        private static double EaseOutCubic(double t) { t = Clamp01(t); double u = 1 - t; return 1 - u * u * u; }
        private static double EaseInOutCubic(double t)
        {
            t = Clamp01(t);
            return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        }
        private static double EaseOutBack(double t, double s = 1.70158)
        {
            t = Clamp01(t);
            double c3 = s + 1;
            return 1 + c3 * Math.Pow(t - 1, 3) + s * Math.Pow(t - 1, 2);
        }
        private static double Bell(double t, double center, double width)
        {
            double d = (t - center) / Math.Max(0.0001, width);
            return Math.Exp(-d * d);
        }

        private static Color Mix(Color a, Color b, double t)
        {
            t = Clamp01(t);
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * t),
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        /// <summary>设置绝对透明度（0–1），忽略原 alpha。</summary>
        private static Color WithA(Color c, double a)
        {
            int al = (int)Math.Round(255 * Clamp01(a));
            return Color.FromArgb(al, c.R, c.G, c.B);
        }

        /// <summary>在原 alpha 基础上再乘一个系数。</summary>
        private static Color Fade(Color c, double mult)
        {
            int al = (int)Math.Round(c.A * Clamp01(mult));
            return Color.FromArgb(al, c.R, c.G, c.B);
        }

        private static Color Lighten(Color c, double t) => Mix(c, Color.FromArgb(255, 255, 255), t);
        private static Color Darken(Color c, double t) => Mix(c, Color.FromArgb(255, 8, 11, 18), t);

        // ───────────────────────── GDI+ 基础绘制 ─────────────────────────
        private static GraphicsPath Round(RectangleF r, float rad)
        {
            float d = Math.Min(rad * 2f, Math.Min(Math.Max(0.01f, r.Width), Math.Max(0.01f, r.Height)));
            var p = new GraphicsPath();
            if (d <= 0.02f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static LinearGradientBrush Lin(RectangleF r, Color a, Color b, float angle)
        {
            var rr = new RectangleF(r.X, r.Y, Math.Max(0.5f, r.Width), Math.Max(0.5f, r.Height));
            return new LinearGradientBrush(rr, a, b, angle);
        }

        private static LinearGradientBrush TriLin(RectangleF r, Color a, Color mid, Color b, float angle = 90f, float midPos = 0.52f)
        {
            var rr = new RectangleF(r.X, r.Y, Math.Max(0.5f, r.Width), Math.Max(0.5f, r.Height));
            var br = new LinearGradientBrush(rr, a, b, angle);
            br.InterpolationColors = new ColorBlend
            {
                Colors = new[] { a, mid, b },
                Positions = new[] { 0f, Math.Max(0.02f, Math.Min(0.98f, midPos)), 1f }
            };
            return br;
        }

        private static void FillRound(Graphics g, Brush b, RectangleF r, float rad)
        {
            using (var p = Round(r, rad)) g.FillPath(b, p);
        }

        private static void FillRound(Graphics g, Brush b, float x, float y, float w, float h, float rad)
        {
            FillRound(g, b, new RectangleF(x, y, w, h), rad);
        }

        private static void DrawRound(Graphics g, Pen p, RectangleF r, float rad)
        {
            using (var path = Round(r, rad)) g.DrawPath(p, path);
        }

        private static void DrawRound(Graphics g, Pen p, float x, float y, float w, float h, float rad)
        {
            DrawRound(g, p, new RectangleF(x, y, w, h), rad);
        }

        private static void FillCircle(Graphics g, Color c, float cx, float cy, float r)
        {
            if (r <= 0.01f) return;
            using (var b = new SolidBrush(c)) g.FillEllipse(b, cx - r, cy - r, r * 2, r * 2);
        }

        private static void StrokeCircle(Graphics g, Color c, float cx, float cy, float r, float w)
        {
            if (r <= 0.01f) return;
            using (var p = new Pen(c, w)) g.DrawEllipse(p, cx - r, cy - r, r * 2, r * 2);
        }

        /// <summary>柔和接触阴影（椭圆径向衰减），替代之前的方块底托。</summary>
        private static void SoftShadow(Graphics g, float cx, float cy, float rx, float ry, double alpha = 0.5)
        {
            if (rx <= 0.1f || ry <= 0.1f || alpha <= 0.005) return;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(cx - rx, cy - ry, rx * 2f, ry * 2f);
                using (var br = new PathGradientBrush(path))
                {
                    br.CenterPoint = new PointF(cx, cy);
                    br.CenterColor = Color.FromArgb((int)Math.Round(255 * Clamp01(alpha)), 2, 5, 12);
                    br.SurroundColors = new[] { Color.FromArgb(0, 2, 5, 12) };
                    br.FocusScales = new PointF(0.18f, 0.18f);
                    g.FillPath(br, path);
                }
            }
        }

        /// <summary>柔和光晕（径向衰减的圆/椭圆）。</summary>
        private static void Glow(Graphics g, float cx, float cy, float rx, float ry, Color c, double alpha)
        {
            if (rx <= 0.05f || ry <= 0.05f || alpha <= 0.005) return;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(cx - rx, cy - ry, rx * 2f, ry * 2f);
                using (var br = new PathGradientBrush(path))
                {
                    br.CenterPoint = new PointF(cx, cy);
                    br.CenterColor = WithA(c, alpha);
                    br.SurroundColors = new[] { WithA(c, 0.0) };
                    br.FocusScales = new PointF(0.12f, 0.12f);
                    g.FillPath(br, path);
                }
            }
        }

        /// <summary>36 设计栅格中按原坐标旋转的小工具。</summary>
        private static GraphicsState RotateAt(Graphics g, float cx, float cy, float deg)
        {
            var st = g.Save();
            if (Math.Abs(deg) > 0.001f)
            {
                g.TranslateTransform(cx, cy);
                g.RotateTransform(deg);
                g.TranslateTransform(-cx, -cy);
            }
            return st;
        }

        private static PointF Bez(PointF p0, PointF p1, PointF p2, PointF p3, double t)
        {
            double u = 1 - t;
            double a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
            return new PointF((float)(a * p0.X + b * p1.X + c * p2.X + d * p3.X),
                              (float)(a * p0.Y + b * p1.Y + c * p2.Y + d * p3.Y));
        }

        // ───────────────────────── 材质 Skin ─────────────────────────
        private sealed class Skin
        {
            public bool On, Low;
            public Color Acc;
            public Color Hi, Mid, Lo, Side, Edge, Dark, Deep, Glass;

            public static Skin For(DeviceItem d)
            {
                bool disc = d == null || !d.Connected;
                bool low = d != null && (d.LowBattery || d.EventKind == "lowbattery" || (d.Connected && d.Battery >= 0 && d.Battery <= 15));
                Color acc = Accent(d);
                if (disc)
                {
                    return new Skin
                    {
                        On = false, Low = false, Acc = acc,
                        Hi = Color.FromArgb(255, 222, 228, 238),
                        Mid = Color.FromArgb(255, 190, 200, 216),
                        Lo = Color.FromArgb(255, 136, 148, 168),
                        Side = Color.FromArgb(255, 100, 112, 134),
                        Edge = Color.FromArgb(255, 74, 84, 102),
                        Dark = Color.FromArgb(255, 72, 81, 98),
                        Deep = Color.FromArgb(255, 36, 42, 55),
                        Glass = Color.FromArgb(255, 44, 53, 68)
                    };
                }
                return new Skin
                {
                    On = true, Low = low, Acc = acc,
                    Hi = Color.FromArgb(255, 255, 254, 255),
                    Mid = Color.FromArgb(255, 231, 239, 250),
                    Lo = Color.FromArgb(255, 168, 186, 214),
                    Side = Color.FromArgb(255, 111, 131, 164),
                    Edge = Color.FromArgb(255, 72, 88, 118),
                    Dark = Color.FromArgb(255, 44, 56, 78),
                    Deep = Color.FromArgb(255, 14, 20, 32),
                    Glass = Color.FromArgb(255, 28, 42, 66)
                };
            }
        }

        /// <summary>白瓷渐变主体（圆角矩形）。</summary>
        private static void Porcelain(Graphics g, RectangleF r, float rad, Skin sk, double alpha = 1.0, double shine = 1.0)
        {
            using (var path = Round(r, rad))
                PorcelainPath(g, path, r, sk, alpha, shine);
        }

        /// <summary>白瓷渐变主体（任意路径），带底部冷影与顶部柔光。</summary>
        private static void PorcelainPath(Graphics g, GraphicsPath path, RectangleF bounds, Skin sk, double alpha = 1.0, double shine = 1.0)
        {
            alpha = Clamp01(alpha);
            var hi = Fade(sk.Hi, alpha);
            var mid = Fade(sk.Mid, alpha);
            var lo = Fade(sk.Lo, alpha);
            if (bounds.Width <= 0.05f || bounds.Height <= 0.05f) return;
            using (var b = TriLin(new RectangleF(bounds.X, bounds.Y - 0.5f, bounds.Width, bounds.Height + 1f), hi, mid, lo, 90f, 0.46f))
                g.FillPath(b, path);

            var st = g.Save();
            try
            {
                g.SetClip(path, CombineMode.Intersect);
                // 底部冷影
                var sy = bounds.Y + bounds.Height * 0.52f;
                using (var sh = Lin(new RectangleF(bounds.X, sy, bounds.Width, bounds.Height * 0.48f),
                           WithA(sk.Side, 0.0), Fade(sk.Side, 0.62 * alpha), 90f))
                    g.FillRectangle(sh, bounds.X, sy, bounds.Width, bounds.Height * 0.48f);
                // 顶部柔光带
                if (shine > 0.01)
                {
                    var gh = bounds.Height * 0.46f;
                    using (var gl = Lin(new RectangleF(bounds.X, bounds.Y, bounds.Width, gh),
                               Color.FromArgb((int)(125 * shine * alpha), 255, 255, 255),
                               Color.FromArgb(0, 255, 255, 255), 90f))
                        g.FillRectangle(gl, bounds.X, bounds.Y, bounds.Width, gh);
                }
                // 左侧窄高光
                using (var side = Lin(new RectangleF(bounds.X, bounds.Y, bounds.Width * 0.32f, bounds.Height),
                           Color.FromArgb((int)(60 * shine * alpha), 255, 255, 255),
                           Color.FromArgb(0, 255, 255, 255), 0f))
                    g.FillRectangle(side, bounds.X, bounds.Y, bounds.Width * 0.32f, bounds.Height);
            }
            finally { g.Restore(st); }

            using (var pen = new Pen(Fade(sk.Edge, 0.62 * alpha), 0.55f))
                g.DrawPath(pen, path);
        }

        /// <summary>深色玻璃屏/面板。</summary>
        private static void GlassPanel(Graphics g, RectangleF r, float rad, Skin sk, bool clip = false)
        {
            using (var p = Round(r, rad))
            {
                using (var b = TriLin(r, Mix(sk.Glass, Color.FromArgb(255, 40, 66, 102), 0.35), sk.Glass, sk.Deep, 115f, 0.45f))
                    g.FillPath(b, p);
                using (var pen = new Pen(Fade(sk.Edge, 0.8), 0.55f)) g.DrawPath(pen, p);
            }
        }

        /// <summary>顶部玻璃反光弧。</summary>
        private static void TopGlint(Graphics g, float x, float y, float w, float h, float a0, float sweep, double alpha, float penW = 0.65f)
        {
            using (var pen = new Pen(Color.FromArgb((int)Math.Round(255 * Clamp01(alpha)), 255, 255, 255), penW))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                g.DrawArc(pen, x, y, w, h, a0, sweep);
            }
        }

        // ───────────────────────── 入口分发 ─────────────────────────
        private static void DrawTileCore(Graphics g, DeviceItem d, long now, bool staticBuild)
        {
            string gl = (d.Glyph ?? "generic").ToLowerInvariant();
            if (d.Aggregate) gl = "hub";
            // ui198：3D 烘焙 PBR 精灵表（资源缺失时自动回退到下方 ui197 矢量实现）
            if (DeviceGlyphSprites.Draw(g, new RectangleF(0f, 0f, 36f, 36f), d, now, staticBuild)) return;
            var sk = Skin.For(d);
            double cyc = CycleMs(gl);
            bool hero = staticBuild || d.BornMonoMs <= 0 || !sk.On;
            double t = 0;
            if (!hero)
            {
                long dt = now - d.BornMonoMs;
                if (dt < 0) dt = 0;
                t = (dt % (long)Math.Max(400, (long)cyc)) / cyc;
            }

            switch (gl)
            {
                case "tws": DrawTws(g, t, hero, sk); break;
                case "headphone": DrawHeadphone(g, t, hero, sk); break;
                case "speaker": DrawSpeaker(g, t, hero, sk); break;
                case "phone": DrawPhone(g, t, hero, sk); break;
                case "gamepad": DrawGamepad(g, t, hero, sk); break;
                case "printer": DrawPrinter(g, t, hero, sk, false); break;
                case "network": DrawPrinter(g, t, hero, sk, true); break;
                case "keyboard": DrawKeyboard(g, t, hero, sk); break;
                case "mouse": DrawMouse(g, t, hero, sk); break;
                case "watch": DrawWatch(g, t, hero, sk); break;
                case "storage": DrawStorage(g, t, hero, sk); break;
                case "camera": DrawCamera(g, t, hero, sk); break;
                case "usb": DrawUsb(g, t, hero, sk); break;
                case "hub": DrawHub(g, t, hero, sk); break;
                default: DrawGeneric(g, t, hero, sk); break;
            }
        }

        // ═════════════════════════ 1. TWS 无线耳机 ═════════════════════════
        // 参考 AirPods 开盖即连：盒盖弹开 → 两只耳机从仓内升起 → 绕竖轴 360° 立体旋转（正面/侧面/背面）
        // → 悬停轻浮 → 回落合盖，循环播放。
        private static void DrawTws(Graphics g, double t, bool hero, Skin sk)
        {
            bool on = sk.On;
            double lo, rise, spin, hover;
            if (hero)
            {
                lo = 1; rise = 1; spin = 0; hover = 0;
            }
            else
            {
                t = Clamp01(t);
                lo = Smooth(0.00, 0.09, t) * (1 - Smooth(0.93, 1.0, t));
                rise = EaseOutCubic(Smooth(0.075, 0.20, t)) * (1 - Smooth(0.83, 0.93, t));
                spin = EaseInOutCubic(Smooth(0.17, 0.62, t)) * Math.PI * 2.0;
                hover = (t > 0.61 && t < 0.86) ? (t - 0.61) / 0.25 : 0;
            }
            double bob = hover > 0 ? Math.Sin(hover * Math.PI * 2) * 0.45 * Math.Min(1, hover * 5) : 0;
            double tiltBreath = hover > 0 ? Math.Sin(hover * Math.PI * 2 + 0.9) * 2.0 * Math.Min(1, hover * 5) : 0;
            double glow = on ? 0.55 + 0.35 * Math.Sin(t * Math.PI * 6 + 0.4) : 0.28;

            // 接触阴影（不是方块底托，只是物体下方的柔和投影）
            SoftShadow(g, 18f, 32.3f, 11.6f, 2.6f, on ? 0.52 : 0.4);

            float open = (float)lo;

            if (open < 0.03f)
            {
                // 闭盖：一体式圆角方盒 + 开合缝（AirPods 式观感，不做成两条分离的胶囊）
                var whole = new RectangleF(6.8f, 13.2f, 22.4f, 19.0f);
                Porcelain(g, whole, 6.1f, sk, 1, 1.0);
                using (var seam = new Pen(WithA(sk.Edge, 0.42), 0.5f))
                    g.DrawLine(seam, 8.0f, 19.5f, 28.0f, 19.5f);
                using (var shl = new Pen(Color.FromArgb(120, 255, 255, 255), 0.42f))
                    g.DrawLine(shl, 8.4f, 20.05f, 27.6f, 20.05f);
                TopGlint(g, 8.8f, 14.1f, 18.2f, 9.2f, 200, 78, 0.58, 0.58f);
            }
            else
            {
                // 1) 开盖后的盒盖（位于耳机后方，微微后仰）
                float lidH = 4.8f + 4.6f * open;
                float lidW = 20.6f - 1.0f * open;
                float lidX = 18f - lidW / 2f;
                float lidY = 20.2f - lidH;
                var stLid = RotateAt(g, 18f, 20.1f, -3.6f * open);
                try
                {
                    var lr = new RectangleF(lidX, lidY, lidW, lidH);
                    Porcelain(g, lr, 4.4f, sk, 0.55 + 0.45 * Smooth(0.02, 0.22, open), 0.92);
                    // 内衬：只做柔和凹面渐变 + 两个若隐若现的收纳窝压痕（无边框，避免像屏幕/画框）
                    double ia = Smooth(0.10, 0.42, open);
                    if (ia > 0.02)
                    {
                        var inner = new RectangleF(lidX + 1.55f, lidY + 1.55f, lidW - 3.1f, Math.Max(1.2f, lidH - 2.75f));
                        using (var ip = Round(inner, Math.Min(inner.Height * 0.5f, 3.2f)))
                        {
                            using (var ib = Lin(inner, WithA(Mix(sk.Hi, sk.Mid, 0.35), 0.55 * ia), WithA(Mix(sk.Mid, sk.Lo, 0.30), 0.55 * ia), 105f))
                                g.FillPath(ib, ip);
                            var s2 = g.Save();
                            try
                            {
                                g.SetClip(ip, CombineMode.Intersect);
                                using (var sh = Lin(new RectangleF(inner.X, inner.Y, inner.Width, inner.Height * 0.52f), WithA(sk.Side, 0.16 * ia), WithA(sk.Side, 0f), 90f))
                                    g.FillRectangle(sh, inner.X, inner.Y, inner.Width, inner.Height * 0.52f);
                                using (var dim = new SolidBrush(WithA(sk.Side, 0.10 * ia)))
                                {
                                    g.FillEllipse(dim, lidX + lidW / 2f - 7.5f, lidY + lidH * 0.45f, 4.8f, 3.2f);
                                    g.FillEllipse(dim, lidX + lidW / 2f + 2.7f, lidY + lidH * 0.45f, 4.8f, 3.2f);
                                }
                            }
                            finally { g.Restore(s2); }
                        }
                    }
                    using (var gl = new Pen(Color.FromArgb((int)(125 * Smooth(0.05, 0.3, open)), 255, 255, 255), 0.5f))
                        g.DrawArc(gl, lidX + 2.2f, lidY + 0.75f, lidW - 4.4f, Math.Max(2.0f, lidH * 0.9f), 198, 144);
                }
                finally { g.Restore(stLid); }

                // 2) 盒身
                var body = new RectangleF(6.8f, 20.2f, 22.4f, 12.0f);
                Porcelain(g, body, 4.8f, sk, 1, 1.0);
                using (var split = new Pen(WithA(sk.Edge, 0.26), 0.45f))
                    g.DrawArc(split, 8.0f, 24.2f, 20.0f, 13.4f, 26, 128);
                TopGlint(g, 8.7f, 21.0f, 18.6f, 11.4f, 198, 88, 0.5, 0.58f);

                // 3) 盒内腔（深色开口）
                var mouth = new RectangleF(8.3f, 19.05f, 19.4f, 3.55f);
                using (var mp = Round(mouth, 1.72f))
                {
                    using (var mb = Lin(mouth, Mix(sk.Deep, sk.Glass, 0.5), sk.Deep, 90f)) g.FillPath(mb, mp);
                    using (var mh = new Pen(WithA(sk.Edge, 0.75 * open), 0.5f)) g.DrawPath(mh, mp);
                    using (var top = new Pen(WithA(sk.Dark, 0.55), 0.8f))
                        g.DrawArc(top, 9.2f, 19.25f, 17.6f, 2.6f, 196, 148);
                }
            }

            // 4) 两只耳机：从盒口升起 + 绕竖轴 360° 旋转（旋转过程中能看到正面与背面）
            if (rise > 0.012 || hero)
            {
                double spinL = hero ? 0.72 : spin;
                double spinR = hero ? -0.95 : -spin;
                float spread = (float)(rise * 1.15);
                float lx = 12.95f - spread + (float)(-Math.Sin(hover * Math.PI * 2) * 0.22);
                float rx = 23.05f + spread + (float)(Math.Sin(hover * Math.PI * 2) * 0.22);
                float cy = 26.6f - (float)(rise * 14.1) - (float)bob;
                var stClip = g.Save();
                try
                {
                    g.SetClip(new RectangleF(2f, 0.4f, 32f, 19.9f), CombineMode.Intersect);
                    DrawEarbud(g, lx, cy, spinL, -7f - (float)tiltBreath, true, sk, glow);
                    DrawEarbud(g, rx, cy, spinR, 7f + (float)tiltBreath, false, sk, glow);
                }
                finally { g.Restore(stClip); }
            }

            // 5) 盒口前沿（盖住耳机柄底部，让“从仓里出来”的层次正确）
            if (open > 0.10f)
            {
                var lip = new RectangleF(8.15f, 19.95f, 19.7f, 2.35f);
                Porcelain(g, lip, 1.17f, sk, 0.96, 1.15);
                using (var lp = new Pen(WithA(sk.Edge, 0.34), 0.42f))
                    g.DrawLine(lp, 10.0f, 20.35f, 26.0f, 20.35f);
            }

            // 指示灯（连接=类别色呼吸；低电=橙色呼吸）
            Color ledC = sk.On ? (sk.Low ? Color.FromArgb(255, 168, 84) : Lighten(sk.Acc, 0.25)) : Color.FromArgb(150, 160, 172);
            float ledA = sk.On ? (0.62f + 0.38f * (float)(0.5 + 0.5 * Math.Sin(t * Math.PI * 6))) : 0.4f;
            Glow(g, 18f, 27.0f, 2.6f, 1.4f, ledC, sk.On ? 0.36 * ledA : 0.1);
            using (var lg = Lin(new RectangleF(0, 26.2f, 0.1f, 1.5f), WithA(sk.Edge, 0.55), WithA(sk.Edge, 0.55), 90f))
                FillRound(g, lg, new RectangleF(17.35f, 26.45f, 1.3f, 1.1f), 0.55f);
            FillCircle(g, WithA(ledC, 0.95 * ledA), 18f, 27.0f, 0.52f);
            using (var lh = new SolidBrush(Color.FromArgb(190, 255, 255, 255))) g.FillEllipse(lh, 17.7f, 26.68f, 0.36f, 0.28f);

            if (sk.On && sk.Low)
            {
                double lp = 0.5 + 0.5 * Math.Sin(t * Math.PI * 2);
                Glow(g, 18f, 27.0f, 4.4f, 2.6f, Color.FromArgb(255, 160, 80), 0.18 + 0.12 * lp);
            }
        }

        private static void DrawEarbud(Graphics g, float cx, float cy, double yaw, float tiltDeg, bool left, Skin sk, double glowA)
        {
            double c = Math.Cos(yaw);
            double sx = 0.36 + 0.64 * Math.Abs(c);
            bool front = c >= -0.02;
            var st = g.Save();
            try
            {
                g.TranslateTransform(cx, cy);
                g.RotateTransform(tiltDeg);
                g.ScaleTransform((float)sx, 1f);

                Color hi = front ? sk.Hi : Mix(sk.Hi, sk.Mid, 0.42);
                Color mid = front ? sk.Mid : Mix(sk.Mid, sk.Lo, 0.34);
                Color lo = front ? sk.Lo : Mix(sk.Lo, sk.Edge, 0.32);
                float sign = left ? 1f : -1f; // +1: 内侧在右；-1: 内侧在左

                // 背面视图：硅胶耳帽从内侧探出（正面不画，避免正面变成“耳朵/把手”）
                if (!front)
                {
                    var tip = new RectangleF(sign > 0 ? 1.5f : -4.95f, -2.8f, 3.45f, 4.2f);
                    using (var tb = TriLin(tip, Color.FromArgb(255, 242, 246, 252), Color.FromArgb(255, 184, 198, 220), Color.FromArgb(255, 124, 142, 168), 95f, 0.5f))
                        FillRound(g, tb, tip, 1.72f);
                    using (var tp = new Pen(Fade(sk.Edge, 0.5), 0.45f)) DrawRound(g, tp, tip, 1.72f);
                    using (var th = new Pen(Color.FromArgb(90, 255, 255, 255), 0.42f))
                        g.DrawArc(th, tip.X + 0.55f, tip.Y + 0.6f, tip.Width - 1.1f, tip.Height - 1.2f, 205, 62);
                }

                // 耳机柄（更细长，接近 AirPods Pro 比例）
                var stem = new RectangleF(-1.05f, 0.5f, 2.1f, 7.1f);
                using (var sb = Lin(stem, hi, lo, 90f)) FillRound(g, sb, stem, 1.05f);
                using (var hl = new Pen(Color.FromArgb(150, 255, 255, 255), 0.44f))
                    g.DrawLine(hl, -0.38f, 1.6f, -0.38f, 6.6f);
                using (var cap = Lin(new RectangleF(-0.95f, 7.05f, 1.9f, 0.85f), sk.Lo, sk.Edge, 90f))
                    FillRound(g, cap, new RectangleF(-0.95f, 7.05f, 1.9f, 0.85f), 0.42f);
                FillCircle(g, WithA(sk.Dark, 0.9), 0f, 6.3f, 0.25f);
                using (var groove = new Pen(WithA(sk.Side, 0.42), 0.38f))
                {
                    groove.StartCap = LineCap.Round; groove.EndCap = LineCap.Round;
                    g.DrawLine(groove, -0.38f, 3.4f, -0.38f, 4.5f);
                }

                // 耳机头（修长的豆状腔体）
                var head = new RectangleF(-2.6f, -4.55f, 5.2f, 7.75f);
                using (var hp = Round(head, 2.6f))
                {
                    using (var hb = TriLin(head, hi, mid, lo, 103f, 0.46f)) g.FillPath(hb, hp);
                    var hs = g.Save();
                    try
                    {
                        g.SetClip(hp, CombineMode.Intersect);
                        using (var sh = Lin(new RectangleF(head.X, 0.3f, head.Width, 3.5f), Color.FromArgb(0, sk.Side), WithA(sk.Side, 0.52f), 90f))
                            g.FillRectangle(sh, head.X, 0.3f, head.Width, 3.5f);
                        using (var gl = Lin(new RectangleF(head.X, head.Y, 2.6f, head.Height), Color.FromArgb(78, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 0f))
                            g.FillRectangle(gl, head.X, head.Y, 2.6f, head.Height);
                    }
                    finally { g.Restore(hs); }
                    using (var ep = new Pen(Fade(sk.Edge, 0.58), 0.48f)) g.DrawPath(ep, hp);
                }
                TopGlint(g, -1.9f, -3.75f, 3.4f, 3.4f, 200, 76, 0.72, 0.58f);

                if (front)
                {
                    // 正面：竖向黑色声学通气窗（位于外侧上沿，随左右镜像）
                    var vs = g.Save();
                    try
                    {
                        g.TranslateTransform(sign * -1.15f, -1.5f);
                        g.RotateTransform(sign * -16f);
                        var vr = new RectangleF(-0.5f, -1.3f, 1.0f, 2.6f);
                        using (var vb = Lin(vr, Color.FromArgb(255, 66, 88, 120), Color.FromArgb(255, 6, 10, 18), 90f))
                            FillRound(g, vb, vr, 0.5f);
                        using (var vh = new Pen(Color.FromArgb(105, 180, 220, 255), 0.26f))
                            g.DrawLine(vh, -0.22f, -0.9f, -0.22f, 0.7f);
                    }
                    finally { g.Restore(vs); }
                    // 内侧入耳传感器：只留一颗很小的深色点，不做彩色光点（避免像眼睛/腮红）
                    float sx2 = sign > 0 ? 1.02f : -1.02f;
                    FillCircle(g, WithA(sk.Dark, 0.80), sx2, 1.25f, 0.30f);
                    using (var sp = new Pen(Color.FromArgb(58, 255, 255, 255), 0.26f))
                        g.DrawArc(sp, sx2 - 0.42f, 1.25f - 0.42f, 0.84f, 0.84f, 200, 70);
                }
                else
                {
                    // 背面：内侧硅胶耳帽 + 泄压孔 + 连接色微光（与正面明显不同）
                    float tcx = sign > 0 ? 3.0f : -3.0f;
                    FillCircle(g, WithA(sk.Dark, 0.9), tcx, -0.35f, 0.52f);
                    Glow(g, tcx, -0.35f, 1.3f, 1.3f, sk.Acc, 0.42 * glowA);
                    FillCircle(g, WithA(sk.Acc, 0.68 * glowA), tcx, -0.35f, 0.25f);
                    using (var vent = new Pen(WithA(sk.Side, 0.55), 0.42f))
                    {
                        vent.StartCap = LineCap.Round; vent.EndCap = LineCap.Round;
                        g.DrawLine(vent, sign * 0.62f, 0.9f, sign * 0.62f, 1.95f);
                    }
                    using (var ts = new Pen(Color.FromArgb(70, 255, 255, 255), 0.4f))
                        g.DrawArc(ts, sign > 0 ? -2.15f : -1.25f, -3.5f, 3.4f, 4.5f, sign > 0 ? 190 : 100, 70);
                }
            }
            finally { g.Restore(st); }
        }

        // ═════════════════════════ 2. 头戴式耳机 ═════════════════════════
        // 专属动作：头梁弹性展开 → 两侧耳罩像戴上一样外摆回弹 → 声波从耳罩两侧一圈圈推出。
        private static void DrawHeadphone(Graphics g, double t, bool hero, Skin sk)
        {
            bool on = sk.On;
            if (hero) t = 0.52;
            double openU = on && !hero ? Smooth(0.06, 0.20, t) * (1 - Smooth(0.90, 1.0, t)) : 1;
            double swingW = on && !hero ? Math.Sin(Math.PI * Clamp01((t - 0.14) / 0.56)) : 0.74;
            double waveGate = on && !hero ? Smooth(0.34, 0.46, t) * (1 - Smooth(0.94, 1.0, t)) : (hero ? 1 : 0);
            float swing = (float)(swingW * 14.0);
            float bob = on && !hero ? (float)(Math.Sin(t * Math.PI * 2) * 0.32) : 0;

            SoftShadow(g, 18f, 32.4f, 11.2f, 2.3f, on ? 0.46 : 0.34);

            // 声波（画在耳罩后面）
            if (waveGate > 0.02)
            {
                for (int side = 0; side < 2; side++)
                {
                    float cx = side == 0 ? 8.1f : 27.9f;
                    for (int i = 0; i < 2; i++)
                    {
                        double wp = (((t * 1.05 + 0.10 + i * 0.5 + side * 0.12) % 1.0) + 1.0) % 1.0;
                        float rr = 3.6f + (float)wp * 4.2f;
                        double a = Math.Pow(1 - wp, 1.7) * 0.85 * waveGate;
                        using (var pen = new Pen(WithA(sk.Acc, a), 1.05f))
                        {
                            pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                            var ar = new RectangleF(cx - rr, 22.6f - rr * 0.95f, rr * 2f, rr * 1.9f);
                            if (side == 0) g.DrawArc(pen, ar, 132, 96);
                            else g.DrawArc(pen, ar, -48, 96);
                        }
                    }
                }
            }

            // 耳罩（左右各自绕轴摆动）
            DrawHeadCup(g, 8.35f + (float)((1 - openU) * 1.3), 22.55f + bob, -1f, swing, sk, on);
            DrawHeadCup(g, 27.65f - (float)((1 - openU) * 1.3), 22.55f + bob, 1f, -swing, sk, on);

            // 头梁（外亮内暗的双层弧形）
            var headState = g.Save();
            try
            {
                float cx = 18f, cy = 19.1f - bob;
                float rx = 9.15f + (float)((openU - 1) * 1.2), ry = 11.5f;
                var band = new RectangleF(cx - rx, cy - ry, rx * 2f, ry * 2f);
                // 两端连接杆（金属）
                for (int s = 0; s < 2; s++)
                {
                    float x = s == 0 ? 8.2f : 26.0f;
                    var stem = new RectangleF(x, 17.0f + bob, 1.8f, 4.6f);
                    using (var sb = Lin(stem, sk.Hi, sk.Lo, 0f)) FillRound(g, sb, stem, 0.9f);
                    using (var sp = new Pen(Fade(sk.Edge, 0.55), 0.45f)) DrawRound(g, sp, stem, 0.9f);
                }
                // 头梁主体：用粗描边加“白瓷外—灰蓝内”三层
                using (var p1 = new Pen(sk.Lo, 3.25f))
                {
                    p1.StartCap = LineCap.Round; p1.EndCap = LineCap.Round;
                    g.DrawArc(p1, band, 192, 156);
                }
                using (var p2 = new Pen(sk.Mid, 2.75f))
                {
                    p2.StartCap = LineCap.Round; p2.EndCap = LineCap.Round;
                    g.DrawArc(p2, band, 192, 156);
                }
                using (var p3 = new Pen(Color.FromArgb(205, 255, 255, 255), 1.05f))
                {
                    p3.StartCap = LineCap.Round; p3.EndCap = LineCap.Round;
                    g.DrawArc(p3, new RectangleF(band.X + 0.25f, band.Y + 0.1f, band.Width - 0.5f, band.Height - 0.5f), 208, 104);
                }
                // 头梁内侧软垫
                using (var p4 = new Pen(WithA(sk.Dark, 0.88), 1.45f))
                {
                    p4.StartCap = LineCap.Round; p4.EndCap = LineCap.Round;
                    g.DrawArc(p4, new RectangleF(cx - rx + 2.2f, cy - ry + 2.2f, (rx - 2.2f) * 2f, (ry - 2.2f) * 2f), 238, 64);
                }
                // 类别色细光弧，只做点缀
                using (var pa = new Pen(WithA(sk.Acc, on ? 0.72 : 0.25), 0.7f))
                {
                    pa.StartCap = LineCap.Round; pa.EndCap = LineCap.Round;
                    g.DrawArc(pa, new RectangleF(band.X + 1.3f, band.Y + 1.4f, band.Width - 2.6f, band.Height - 2.6f), 196, 48);
                }
            }
            finally { g.Restore(headState); }
        }

        private static void DrawHeadCup(Graphics g, float cx, float cy, float inward, float swingDeg, Skin sk, bool on)
        {
            var st = RotateAt(g, cx, cy, swingDeg);
            try
            {
                // 外侧耳罩壳
                var outer = new RectangleF(cx - 3.35f, cy - 5.35f, 6.7f, 10.7f);
                Porcelain(g, outer, 3.15f, sk, 1, 1.05);
                // 外盖装饰环与类别色灯
                var cap = new RectangleF(cx - 2.05f, cy - 3.9f, 4.1f, 7.8f);
                using (var cp = Round(cap, 2.05f))
                {
                    using (var cb = Lin(cap, Mix(sk.Lo, sk.Edge, 0.25), sk.Lo, 100f)) g.FillPath(cb, cp);
                    using (var pen = new Pen(WithA(sk.Acc, on ? 0.62 : 0.22), 0.65f)) g.DrawPath(pen, cp);
                }
                using (var hl = new Pen(Color.FromArgb(165, 255, 255, 255), 0.55f))
                    g.DrawLine(hl, cx - 2.7f, cy - 3.7f, cx - 2.7f, cy + 2.6f);
                // 内侧耳垫（深色软垫，朝内的一侧）
                float ix = cx + (inward < 0 ? 1.55f : -5.15f);
                var pad = new RectangleF(ix, cy - 4.55f, 3.6f, 9.1f);
                using (var pb = Lin(pad, Color.FromArgb(255, 68, 84, 112), sk.Deep, 90f))
                    FillRound(g, pb, pad, 1.8f);
                using (var pp = new Pen(WithA(sk.Acc, on ? 0.78 : 0.22), 0.62f))
                    DrawRound(g, pp, pad.X + 0.55f, pad.Y + 0.75f, pad.Width - 1.1f, pad.Height - 1.5f, 1.4f);
                // 耳垫小高光
                using (var ph = new Pen(Color.FromArgb(72, 255, 255, 255), 0.45f))
                    g.DrawLine(ph, pad.X + 1.0f, pad.Y + 1.5f, pad.X + 1.0f, pad.Bottom - 2.0f);
            }
            finally { g.Restore(st); }
        }

        // ═════════════════════════ 3. 蓝牙音箱 ═════════════════════════
        // 专属动作：上下振膜交替泵动、网罩灯带呼吸、两侧声波扩散（不旋转）。
        private static void DrawSpeaker(Graphics g, double t, bool hero, Skin sk)
        {
            bool on = sk.On;
            if (hero) t = 0.52;
            double pumpA = on && !hero ? Math.Sin(t * Math.PI * 4) : 0.85;
            double pumpB = on && !hero ? Math.Sin(t * Math.PI * 4 + Math.PI) : -0.65;
            double wob = on && !hero ? 0.35 * Math.Sin(t * Math.PI * 4 + Math.PI * 0.5) : 0;
            float dy = (float)(-0.42 * Math.Abs(wob));
            double waveGate = on && !hero ? Smooth(0.06, 0.22, t) * (1 - Smooth(0.92, 1.0, t)) : (hero ? 1 : 0);

            SoftShadow(g, 18f, 32.2f, 9.8f, 2.1f, on ? 0.52 : 0.38);

            // 声波（两侧向外推进）
            if (waveGate > 0.02)
            {
                for (int side = 0; side < 2; side++)
                {
                    for (int i = 0; i < 2; i++)
                    {
                        double wp = (((t * 1.15 + i * 0.5 + side * 0.08) % 1.0) + 1.0) % 1.0;
                        float rr = 8.1f + (float)wp * 5.2f;
                        double a = Math.Pow(1 - wp, 1.7) * 0.88 * waveGate;
                        using (var pen = new Pen(WithA(sk.Acc, a), 1.1f))
                        {
                            pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                            var ar = new RectangleF(18f - rr, 18.1f - rr, rr * 2f, rr * 2f);
                            if (side == 0) g.DrawArc(pen, ar, 146, 64);
                            else g.DrawArc(pen, ar, -30, 64);
                        }
                    }
                }
            }

            var st = g.Save();
            try
            {
                g.TranslateTransform(0f, dy);
                // 音箱深色声学机身
                var body = new RectangleF(10.0f, 5.5f, 16.0f, 25.2f);
                using (var bp = Round(body, 7.9f))
                {
                    using (var bb = TriLin(body, Color.FromArgb(255, 74, 92, 122), Color.FromArgb(255, 38, 50, 74), Color.FromArgb(255, 12, 17, 28), 90f, 0.42f))
                        g.FillPath(bb, bp);
                    var ss = g.Save();
                    try
                    {
                        g.SetClip(bp, CombineMode.Intersect);
                        // 侧边高光与底部反光
                        using (var hb = Lin(new RectangleF(10.2f, 8.0f, 4.2f, 19.0f), Color.FromArgb(85, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 0f))
                            g.FillRectangle(hb, 10.2f, 8.0f, 4.2f, 19.0f);
                        // 声学网罩：细点阵
                        using (var dot = new SolidBrush(Color.FromArgb(42, 255, 255, 255)))
                        {
                            for (int row = 0; row < 8; row++)
                            {
                                float yy = 11.2f + row * 1.72f;
                                for (int col = 0; col < 5; col++)
                                {
                                    float xx = 12.6f + col * 2.7f + ((row & 1) == 0 ? 0f : 1.1f);
                                    if (xx < 23.4f) g.FillEllipse(dot, xx, yy, 0.62f, 0.62f);
                                }
                            }
                        }
                    }
                    finally { g.Restore(ss); }
                    using (var rim = new Pen(WithA(sk.Acc, on ? 0.62 : 0.22), 0.8f)) g.DrawPath(rim, bp);
                }

                // 上/下白瓷封盖（与深色机身形成高级撞色）
                Porcelain(g, new RectangleF(9.85f, 5.15f, 16.3f, 5.2f), 4.1f, sk, 1, 1.15);
                Porcelain(g, new RectangleF(9.85f, 25.75f, 16.3f, 5.1f), 4.1f, sk, 0.98, 0.85);

                // 顶部控制条与 LED
                using (var cb = new SolidBrush(WithA(sk.Deep, 0.88))) FillRound(g, cb, new RectangleF(13.9f, 7.35f, 8.2f, 1.65f), 0.82f);
                FillCircle(g, WithA(Color.White, 0.55), 15.4f, 8.18f, 0.42f);
                FillCircle(g, WithA(Color.White, 0.36), 18.0f, 8.18f, 0.42f);
                FillCircle(g, WithA(sk.Acc, on ? 0.95 : 0.35), 20.6f, 8.18f, 0.5f);
                if (on) Glow(g, 20.6f, 8.18f, 2.2f, 1.4f, sk.Acc, 0.45);

                // 两个振膜（随节拍交替伸缩，内圈类别色）
                DrawSpeakerDriver(g, 18f, 15.15f, 4.05f, pumpA, sk, on);
                DrawSpeakerDriver(g, 18f, 22.05f, 3.55f, pumpB, sk, on);

                // 底部指示条
                using (var ledS = new SolidBrush(WithA(sk.Acc, on ? 0.90 : 0.25))) FillRound(g, ledS, new RectangleF(15.6f, 28.1f, 4.8f, 0.62f), 0.31f);
                if (on) Glow(g, 18f, 28.4f, 4.4f, 1.5f, sk.Acc, 0.24);
            }
            finally { g.Restore(st); }
        }

        private static void DrawSpeakerDriver(Graphics g, float cx, float cy, float R, double pump, Skin sk, bool on)
        {
            // 外框
            FillCircle(g, Color.FromArgb(255, 8, 12, 20), cx, cy, R + 0.75f);
            StrokeCircle(g, WithA(sk.Acc, on ? 0.55 : 0.2), cx, cy, R + 0.55f, 0.72f);
            FillCircle(g, Color.FromArgb(255, 28, 40, 62), cx, cy, R);
            float r = R * (0.72f + 0.16f * (float)pump);
            if (r < 0.7f) r = 0.7f;
            // 振膜纸盆：中心深、外沿带类别色
            Glow(g, cx, cy, R * 1.15f, R * 1.15f, sk.Acc, on ? 0.24 + 0.20 * Math.Abs(pump) : 0.06);
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(cx - r, cy - r, r * 2f, r * 2f);
                using (var br = new PathGradientBrush(path))
                {
                    br.CenterPoint = new PointF(cx - r * 0.15f, cy - r * 0.2f);
                    br.CenterColor = Mix(sk.Acc, Color.White, 0.55);
                    br.SurroundColors = new[] { Mix(sk.Acc, sk.Deep, on ? 0.45 : 0.82) };
                    g.FillPath(br, path);
                }
            }
            StrokeCircle(g, Color.FromArgb(90, 255, 255, 255), cx, cy, r, 0.42f);
            FillCircle(g, Mix(sk.Deep, sk.Acc, on ? 0.35 : 0.05), cx, cy, r * 0.42f);
            using (var hl = new Pen(Color.FromArgb(150, 255, 255, 255), 0.5f))
                g.DrawArc(hl, cx - r * 0.72f, cy - r * 0.72f, r * 1.44f, r * 1.44f, 200, 70);
        }

        // ═════════════════════════ 4. 手机 ═════════════════════════
        // 专属动作：手机轻微抬升回正 → 屏幕点亮、壁纸流光 → 通知胶囊弹性滑入 → 外圈连接涟漪扩散（不旋转）。
        private static void DrawPhone(Graphics g, double t, bool hero, Skin sk)
        {
            bool on = sk.On;
            if (hero) t = 0.50;
            double lift = on && !hero ? EaseOutBack(Smooth(0.0, 0.17, t)) : 1;
            float dy = -1.4f * (float)lift;
            float tilt = on && !hero ? 2.4f * (1 - (float)lift) + 0.85f * (float)Math.Sin(t * Math.PI * 2) : 0f;
            double wake = on && !hero ? Smooth(0.04, 0.22, t) : (hero ? 1 : 0);
            double np = on && !hero ? EaseOutBack(Smooth(0.18, 0.40, t)) : 1;
            double na = on && !hero ? Smooth(0.17, 0.31, t) * (1 - Smooth(0.88, 0.99, t)) : (hero ? 1 : 0);
            double ringGate = on && !hero ? Smooth(0.18, 0.32, t) * (1 - Smooth(0.92, 1.0, t)) : (hero ? 1 : 0);

            SoftShadow(g, 18f, 32.6f, 8.4f, 1.9f, on ? 0.48 : 0.34);

            // 外圈连接涟漪（在机身后面，只露出外沿）
            if (ringGate > 0.02)
            {
                for (int i = 0; i < 2; i++)
                {
                    double wp = (((t * 1.0 + i * 0.5) % 1.0) + 1.0) % 1.0;
                    float ex = 0.5f + (float)wp * 2.4f;
                    double a = Math.Pow(1 - wp, 1.8) * 0.52 * ringGate;
                    using (var pen = new Pen(WithA(sk.Acc, a), 0.84f))
                        DrawRound(g, pen, new RectangleF(10.2f - ex, 3.3f - ex, 15.6f + ex * 2f, 29.4f + ex * 2f), 4.5f + ex);
                }
            }

            var st = g.Save();
            try
            {
                g.TranslateTransform(18f, 18f + dy);
                g.RotateTransform(tilt);
                g.TranslateTransform(-18f, -18f);

                // 侧键（先画，贴在机身边缘）
                using (var sb = Lin(new RectangleF(25.6f, 11.0f, 1.3f, 4.8f), sk.Mid, sk.Side, 0f))
                    FillRound(g, sb, new RectangleF(25.6f, 11.0f, 1.35f, 4.8f), 0.65f);
                using (var mb = Lin(new RectangleF(9.1f, 9.8f, 1.2f, 3.2f), sk.Mid, sk.Side, 0f))
                    FillRound(g, mb, new RectangleF(9.1f, 9.8f, 1.2f, 3.2f), 0.6f);

                // 金属中框 + 白瓷背板边
                var frame = new RectangleF(10.2f, 3.3f, 15.6f, 29.4f);
                Porcelain(g, frame, 4.55f, sk, 1, 1.15);
                using (var rim = new Pen(WithA(sk.Acc, on ? 0.30 : 0.12), 0.55f)) DrawRound(g, rim, frame.X + 0.55f, frame.Y + 0.55f, frame.Width - 1.1f, frame.Height - 1.1f, 4.0f);

                // 屏幕
                var scr = new RectangleF(11.65f, 4.9f, 12.7f, 26.2f);
                using (var sp = Round(scr, 3.25f))
                {
                    using (var sb = Lin(scr, Color.FromArgb(255, 16, 24, 40), Color.FromArgb(255, 7, 11, 20), 90f)) g.FillPath(sb, sp);
                    var ss = g.Save();
                    try
                    {
                        g.SetClip(sp, CombineMode.Intersect);
                        if (wake > 0.01)
                        {
                            // 流光壁纸：两团缓慢漂移的类别色光
                            float gx1 = 14.8f + (float)(Math.Sin(t * Math.PI * 2) * 1.4);
                            float gy1 = 14.5f + (float)(Math.Cos(t * Math.PI * 2) * 2.2);
                            Glow(g, gx1, gy1, 8.4f, 10.4f, sk.Acc, 0.58 * wake);
                            Color c2 = Mix(sk.Acc, Color.FromArgb(255, 166, 128, 255), 0.66);
                            float gx2 = 21.6f + (float)(Math.Cos(t * Math.PI * 2 + 0.6) * 1.2);
                            float gy2 = 26.2f + (float)(Math.Sin(t * Math.PI * 2 + 0.4) * 2.0);
                            Glow(g, gx2, gy2, 8.8f, 9.4f, c2, 0.52 * wake);

                            // 壁纸斜向流光
                            var shSt = g.Save();
                            try
                            {
                                g.TranslateTransform(17f, 18f);
                                g.RotateTransform(-24f);
                                float sweep = -18f + (float)(((t * 0.9) % 1.0) * 36f);
                                using (var sb = Lin(new RectangleF(sweep, -20f, 4.6f, 40f), Color.FromArgb(0, 255, 255, 255), Color.FromArgb((int)(48 * wake), 255, 255, 255), 0f))
                                    g.FillRectangle(sb, sweep, -20f, 4.6f, 40f);
                            }
                            finally { g.Restore(shSt); }
                        }

                        // 灵动岛
                        FillRound(g, new SolidBrush(Color.FromArgb(245, 4, 6, 11)), new RectangleF(16.15f, 5.65f, 3.7f, 1.08f), 0.54f);
                        if (wake > 0.05) FillCircle(g, WithA(sk.Acc, 0.85 * wake), 18.9f, 6.19f, 0.25f);

                        // 通知胶囊：弹性滑入 + 轻浮
                        if (na > 0.02)
                        {
                            float ny = 9.15f - (float)((1 - np) * 2.8) + (float)(0.26 * Math.Sin(t * Math.PI * 4) * (np >= 0.99 ? 1 : 0));
                            var card = new RectangleF(12.85f, ny, 10.3f, 5.05f);
                            using (var cb = Lin(card, Color.FromArgb((int)(82 * na), 255, 255, 255), Color.FromArgb((int)(34 * na), 255, 255, 255), 90f))
                                FillRound(g, cb, card, 1.55f);
                            using (var cp = new Pen(Color.FromArgb((int)(120 * na), 255, 255, 255), 0.42f)) DrawRound(g, cp, card, 1.55f);
                            Glow(g, 14.3f, ny + 2.0f, 2.2f, 2.2f, sk.Acc, 0.55 * na);
                            FillCircle(g, WithA(sk.Acc, 0.96 * na), 14.3f, ny + 2.0f, 0.92f);
                            using (var dot = new SolidBrush(Color.FromArgb((int)(235 * na), 255, 255, 255)))
                            {
                                FillRound(g, dot, new RectangleF(15.75f, ny + 1.25f, 5.1f, 0.72f), 0.36f);
                                using (var b2 = new SolidBrush(Color.FromArgb((int)(125 * na), 255, 255, 255)))
                                {
                                    FillRound(g, b2, new RectangleF(15.75f, ny + 2.55f, 3.7f, 0.62f), 0.31f);
                                    FillRound(g, b2, new RectangleF(15.75f, ny + 3.65f, 2.5f, 0.52f), 0.26f);
                                }
                            }
                        }

                        // Home indicator
                        using (var hb = new SolidBrush(Color.FromArgb((int)(118 * Math.Max(0.22, wake)), 255, 255, 255)))
                            FillRound(g, hb, new RectangleF(16.0f, 29.25f, 4.0f, 0.55f), 0.28f);

                        // 玻璃斜高光
                        using (var gl = Lin(new RectangleF(11.7f, 4.9f, 7.0f, 15.0f), Color.FromArgb(34, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 55f))
                            g.FillRectangle(gl, 11.7f, 4.9f, 7.0f, 15.0f);
                        // 底部暗角
                        using (var bv = Lin(new RectangleF(11.7f, 24.0f, 12.6f, 7.2f), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(70, 0, 0, 0), 90f))
                            g.FillRectangle(bv, 11.7f, 24.0f, 12.6f, 7.2f);
                    }
                    finally { g.Restore(ss); }
                    using (var ep = new Pen(Color.FromArgb(150, 8, 12, 20), 0.62f)) g.DrawPath(ep, sp);
                }
                // 屏幕玻璃边缘细高光
                using (var sg = new Pen(Color.FromArgb(150, 255, 255, 255), 0.45f))
                    g.DrawArc(sg, 11.9f, 5.1f, 12.2f, 12.2f, 200, 70);
            }
            finally { g.Restore(st); }
        }

        // ═════════════════════════ 5. 游戏手柄 ═════════════════════════
        // 专属动作（绝不复用耳机旋转）：摇杆画圈推拉 + ABXY 连按 + 肩键/机身震动脉冲。
        private static GraphicsPath PadPath()
        {
            var p = new GraphicsPath();
            p.StartFigure();
            p.AddBezier(10.8f, 10.2f, 13.2f, 8.25f, 22.8f, 8.25f, 25.2f, 10.2f);
            p.AddBezier(25.2f, 10.2f, 27.9f, 10.6f, 31.35f, 13.4f, 31.35f, 18.55f);
            p.AddBezier(31.35f, 18.55f, 31.35f, 22.8f, 30.75f, 28.6f, 27.55f, 29.4f);
            p.AddBezier(27.55f, 29.4f, 24.75f, 30.0f, 23.4f, 26.0f, 22.15f, 22.4f);
            p.AddBezier(22.15f, 22.4f, 21.45f, 20.8f, 20.15f, 20.3f, 18.0f, 20.3f);
            p.AddBezier(18.0f, 20.3f, 15.85f, 20.3f, 14.55f, 20.8f, 13.85f, 22.4f);
            p.AddBezier(13.85f, 22.4f, 12.6f, 26.0f, 11.25f, 30.0f, 8.45f, 29.4f);
            p.AddBezier(8.45f, 29.4f, 5.25f, 28.6f, 4.65f, 22.8f, 4.65f, 18.55f);
            p.AddBezier(4.65f, 18.55f, 4.65f, 13.4f, 8.1f, 10.6f, 10.8f, 10.2f);
            p.CloseFigure();
            return p;
        }

        private static void DrawGamepad(Graphics g, double t, bool hero, Skin sk)
        {
            bool on = sk.On;
            double roll = 0, pressA = 0, pressB = 0, pressY = 0, pressX = 0, rumble = 0, rollAng = 1.05;
            if (hero)
            {
                roll = 1; rollAng = 1.08;
                pressA = 0.92; pressB = 0.45; pressY = 0.08; pressX = 0.12;
            }
            else if (on)
            {
                roll = Smooth(0.12, 0.20, t) * (1 - Smooth(0.58, 0.66, t));
                rollAng = 0.6 + Math.PI * 2.0 * EaseInOutCubic(Smooth(0.14, 0.66, t));
                pressA = Bell(t, 0.30, 0.042);
                pressB = Bell(t, 0.385, 0.042);
                pressY = Bell(t, 0.47, 0.042);
                pressX = Bell(t, 0.555, 0.042);
                rumble = Bell(t, 0.65, 0.075);
            }
            float shakeX = on && !hero ? (float)(Math.Sin(t * Math.PI * 44) * 0.5 * rumble) : 0f;
            float shakeRot = on && !hero ? (float)(Math.Sin(t * Math.PI * 30) * 1.1 * rumble) : 0f;
            float liftY = on && !hero ? -(float)(0.55 * Math.Sin(Math.PI * Clamp01(t / 0.78))) : 0f;

            SoftShadow(g, 18f, 31.4f, 11.8f, 2.4f, on ? 0.52 : 0.36);

            // 肩键（在主体后面，仅露出上缘）
            var pre = RotateAt(g, 18f, 18f, shakeRot);
            try
            {
                g.TranslateTransform(shakeX, liftY);
                for (int s = 0; s < 2; s++)
                {
                    float bx = s == 0 ? 6.2f : 22.9f;
                    var sh = new RectangleF(bx, 10.9f, 6.9f, 3.6f);
                    Porcelain(g, sh, 1.55f, sk, 0.96, 0.8);
                    var st2 = RotateAt(g, bx + 3.45f, 16.2f, s == 0 ? 12f : -12f);
                    g.Restore(st2);
                }

                var path = PadPath();
                try
                {
                    var bounds = new RectangleF(4.4f, 8.2f, 27.2f, 21.8f);
                    PorcelainPath(g, path, bounds, sk, 1, 1.05);
                    var stClip = g.Save();
                    try
                    {
                        g.SetClip(path, CombineMode.Intersect);
                        // 机身高光与底部类别色反射
                        Glow(g, 12.0f, 12.2f, 9.0f, 6.0f, Color.White, 0.32);
                        using (var under = Lin(new RectangleF(4.4f, 23.0f, 27.2f, 7.0f), Color.FromArgb(0, sk.Acc), WithA(sk.Acc, on ? 0.26 : 0.04), 90f))
                            g.FillRectangle(under, 4.4f, 23.0f, 27.2f, 7.0f);
                        // 握把内侧阴影
                        using (var gs = Lin(new RectangleF(6.2f, 22.2f, 6.0f, 7.6f), Color.FromArgb(0, sk.Side), WithA(sk.Side, 0.40), 90f))
                            g.FillRectangle(gs, 6.2f, 22.2f, 6.0f, 7.6f);
                        using (var gs2 = Lin(new RectangleF(23.8f, 22.2f, 6.0f, 7.6f), Color.FromArgb(0, sk.Side), WithA(sk.Side, 0.40), 90f))
                            g.FillRectangle(gs2, 23.8f, 22.2f, 6.0f, 7.6f);
                        // 横向高光带
                        using (var band = Lin(new RectangleF(8.0f, 9.0f, 20.0f, 4.2f), Color.FromArgb(120, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                            g.FillEllipse(band, 7.5f, 9.2f, 21.0f, 5.4f);
                    }
                    finally { g.Restore(stClip); }
                    using (var ap = new Pen(WithA(sk.Acc, on ? 0.42 : 0.15), 0.78f)) g.DrawPath(ap, path);
                    // 顶部细高光轮廓
                    TopGlint(g, 10.8f, 9.3f, 14.4f, 13.0f, 204, 132, 0.44, 0.55f);
                }
                finally { path.Dispose(); }

                // ── 方向键（左）
                var dp = new SolidBrush(sk.Dark);
                using (var dpg = Lin(new RectangleF(8.0f, 13.3f, 6.2f, 5.8f), Color.FromArgb(255, 72, 88, 114), sk.Deep, 115f))
                {
                    FillRound(g, dpg, new RectangleF(8.1f, 15.15f, 6.0f, 2.15f), 0.75f);
                    FillRound(g, dpg, new RectangleF(10.05f, 13.25f, 2.15f, 5.95f), 0.75f);
                }
                using (var dh = new Pen(Color.FromArgb(80, 255, 255, 255), 0.42f))
                {
                    g.DrawLine(dh, 8.8f, 15.55f, 13.4f, 15.55f);
                    g.DrawLine(dh, 10.4f, 13.95f, 10.4f, 18.5f);
                }
                FillCircle(g, WithA(sk.Edge, 0.8), 11.12f, 16.22f, 0.55f);

                // ── ABXY（右）
                DrawPadFaceButton(g, 24.9f, 13.45f, Color.FromArgb(255, 255, 206, 92), pressY, sk, on);
                DrawPadFaceButton(g, 27.45f, 16.05f, Color.FromArgb(255, 255, 120, 146), pressB, sk, on);
                DrawPadFaceButton(g, 24.9f, 18.65f, Color.FromArgb(255, 118, 228, 166), pressA, sk, on);
                DrawPadFaceButton(g, 22.35f, 16.05f, Color.FromArgb(255, 116, 188, 255), pressX, sk, on);

                // ── 双摇杆（左摇杆画圈，右摇杆小幅反向）
                double dxL = Math.Cos(rollAng) * 1.42 * roll;
                double dyL = Math.Sin(rollAng) * 1.42 * roll;
                double aR = rollAng + Math.PI;
                double dxR = Math.Cos(aR) * 0.9 * roll;
                double dyR = Math.Sin(aR) * 0.9 * roll;
                DrawPadStick(g, 13.1f, 21.45f, (float)dxL, (float)dyL, 2.7f, sk, on, roll > 0.05);
                DrawPadStick(g, 22.9f, 21.45f, (float)dxR, (float)dyR, 2.7f, sk, on, roll > 0.05);

                // ── 中央 Guide 键 / 视图/菜单
                Glow(g, 18f, 13.25f, 3.2f, 3.2f, sk.Acc, on ? 0.28 + 0.20 * Math.Abs(Math.Sin(t * Math.PI * 4)) : 0.05);
                FillCircle(g, sk.Deep, 18f, 13.25f, 1.95f);
                using (var gr = Lin(new RectangleF(16.1f, 11.35f, 3.8f, 3.8f), sk.Hi, sk.Lo, 90f))
                {
                    using (var gb = new SolidBrush(Mix(sk.Mid, sk.Dark, 0.5))) g.FillEllipse(gb, 16.45f, 11.7f, 3.1f, 3.1f);
                }
                FillCircle(g, WithA(sk.Acc, on ? 0.92 : 0.3), 18f, 13.25f, 0.78f);
                using (var gh = new SolidBrush(Color.FromArgb(190, 255, 255, 255))) g.FillEllipse(gh, 17.62f, 12.86f, 0.42f, 0.32f);
                FillRound(g, new SolidBrush(WithA(sk.Dark, 0.9)), new RectangleF(15.3f, 15.45f, 1.65f, 0.78f), 0.39f);
                FillRound(g, new SolidBrush(WithA(sk.Dark, 0.9)), new RectangleF(19.05f, 15.45f, 1.65f, 0.78f), 0.39f);
                // 底部麦克风/扬声器小孔
                using (var hole = new SolidBrush(WithA(sk.Edge, 0.55)))
                {
                    for (int i = 0; i < 3; i++) g.FillEllipse(hole, 16.65f + i * 0.82f, 18.55f, 0.5f, 0.5f);
                }

                // 震动强调线（只在 rumble 时刻出现）：贴着握把外沿的短弧，不悬空成两条竖杠
                if (rumble > 0.06 && on)
                {
                    double ra = Math.Min(1, rumble * 1.25) * 0.82;
                    using (var pen = new Pen(WithA(Lighten(sk.Acc, 0.35), ra), 0.95f))
                    {
                        pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                        g.DrawArc(pen, 1.6f, 16.2f, 8.2f, 12.4f, 152, 34);
                        g.DrawArc(pen, 26.2f, 16.2f, 8.2f, 12.4f, -6, 34);
                    }
                }
            }
            finally { g.Restore(pre); }
        }

        private static void DrawPadFaceButton(Graphics g, float cx, float cy, Color c, double press, Skin sk, bool on)
        {
            float pr = (float)Clamp(press, 0, 1);
            float R = 1.42f + pr * 0.28f;
            if (on && pr > 0.05) Glow(g, cx, cy, 3.1f, 3.1f, c, 0.55 * pr);
            FillCircle(g, sk.Deep, cx, cy, R + 0.55f);
            StrokeCircle(g, WithA(sk.Edge, 0.75), cx, cy, R + 0.45f, 0.35f);
            Color cc = on ? c : Mix(c, Color.FromArgb(150, 155, 165), 0.78);
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(cx - R, cy - R, R * 2f, R * 2f);
                using (var br = new PathGradientBrush(path))
                {
                    br.CenterPoint = new PointF(cx - R * 0.25f, cy - R * 0.3f);
                    br.CenterColor = Lighten(cc, 0.62 + 0.25 * pr);
                    br.SurroundColors = new[] { Darken(cc, 0.34) };
                    g.FillPath(br, path);
                }
            }
            FillCircle(g, Color.FromArgb(175, 255, 255, 255), cx - R * 0.3f, cy - R * 0.36f, R * 0.24f);
        }

        private static void DrawPadStick(Graphics g, float cx, float cy, float ox, float oy, float wellR, Skin sk, bool on, bool moving)
        {
            FillCircle(g, Color.FromArgb(255, 8, 12, 20), cx, cy, wellR + 0.55f);
            StrokeCircle(g, WithA(sk.Edge, 0.72), cx, cy, wellR + 0.42f, 0.38f);
            FillCircle(g, Color.FromArgb(255, 30, 42, 64), cx, cy, wellR);
            // 摇杆轨迹提示弧
            if (moving)
            {
                using (var pen = new Pen(WithA(sk.Acc, 0.7), 0.62f))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                    g.DrawArc(pen, cx - wellR + 0.45f, cy - wellR + 0.45f, (wellR - 0.45f) * 2f, (wellR - 0.45f) * 2f, 195, 95);
                }
            }
            float capR = 1.88f;
            float px = cx + ox, py = cy + oy;
            // 杆头阴影
            SoftShadow(g, px + 0.3f, py + 0.55f, capR * 1.15f, capR * 0.95f, 0.6);
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(px - capR, py - capR, capR * 2f, capR * 2f);
                using (var br = new PathGradientBrush(path))
                {
                    br.CenterPoint = new PointF(px - capR * 0.3f, py - capR * 0.35f);
                    br.CenterColor = sk.Hi;
                    br.SurroundColors = new[] { sk.Lo };
                    g.FillPath(br, path);
                }
            }
            StrokeCircle(g, Fade(sk.Edge, 0.62), px, py, capR, 0.42f);
            // 摇杆帽凹面与防滑纹
            FillCircle(g, Mix(sk.Mid, sk.Side, 0.45), px, py, 1.1f);
            StrokeCircle(g, Color.FromArgb(90, 255, 255, 255), px, py, 0.78f, 0.4f);
            FillCircle(g, WithA(sk.Acc, on ? 0.78 : 0.2), px, py, 0.4f);
        }

        // ═════════════════════════ 6. 打印机 / 网络打印机 ═════════════════════════
        // 专属动作：顶进纸抬起 → 机身轻震 → 出纸口弹出一张带版面的纸（弹性过冲、悬停）→ 缩回循环。
        // 网络打印机额外有顶部 Wi-Fi 弧逐层点亮。
        private static void DrawPrinter(Graphics g, double t, bool hero, Skin sk, bool network)
        {
            bool on = sk.On;
            if (hero) t = 0.78;
            double tProg = on && !hero ? t : 0;
            double feed = on && !hero ? Math.Sin(Math.PI * Clamp01((t - 0.03) / 0.30)) * 0.95 : 0;
            double rawOut = 0;
            if (on)
            {
                if (hero) rawOut = 1;
                else rawOut = Smooth(0.16, 0.62, t) * (1 - Smooth(0.90, 1.0, t));
            }
            double outP = rawOut <= 0.001 ? 0 : EaseOutBack(rawOut, 1.25);
            if (outP > 1.085) outP = 1.085;
            double ejectShake = on && !hero ? Bell(t, 0.58, 0.055) : 0;
            float bodyShake = (float)(ejectShake * 0.42 * Math.Sin(t * Math.PI * 40));
            double ledPulse = on ? (hero ? 1 : (0.55 + 0.45 * Math.Sin(t * Math.PI * 6))) : 0;

            SoftShadow(g, 18f, 31.2f, 12.6f, 2.2f, on ? 0.52 : 0.38);

            var st = g.Save();
            try
            {
                g.TranslateTransform(bodyShake, 0f);

                // 顶部进纸（从后托盘露出一截，进纸时上抬）
                var topPaper = new RectangleF(8.0f, 3.35f - (float)feed, 13.5f, 8.1f);
                using (var tp = Lin(topPaper, Color.FromArgb(255, 255, 255, 255), sk.Mid, 90f))
                    FillRound(g, tp, topPaper, 0.9f);
                using (var tpp = new Pen(Fade(sk.Edge, 0.55), 0.48f)) DrawRound(g, tpp, topPaper, 0.9f);
                using (var tl = new Pen(WithA(sk.Edge, 0.35), 0.5f))
                {
                    g.DrawLine(tl, 9.8f, topPaper.Y + 2.0f, 19.6f, topPaper.Y + 2.0f);
                    g.DrawLine(tl, 9.8f, topPaper.Y + 3.4f, 17.0f, topPaper.Y + 3.4f);
                }

                // 后托盘（深色槽）
                var tray = new RectangleF(7.2f, 7.55f, 16.8f, 4.5f);
                using (var trb = Lin(tray, Color.FromArgb(255, 72, 88, 114), Color.FromArgb(255, 18, 26, 42), 90f))
                    FillRound(g, trb, tray, 1.8f);
                using (var slot = new SolidBrush(sk.Deep)) FillRound(g, slot, new RectangleF(8.15f, 8.25f, 14.9f, 1.45f), 0.72f);
                using (var trp = new Pen(Fade(sk.Edge, 0.6), 0.45f)) DrawRound(g, trp, tray, 1.8f);

                // 机身
                var body = new RectangleF(5.0f, 10.85f, 26.0f, 12.1f);
                Porcelain(g, body, 3.25f, sk, 1, 1.1);
                // 机身顶部高光与扫描台上盖分缝
                using (var seam = new Pen(WithA(sk.Edge, 0.34), 0.45f))
                    g.DrawArc(seam, 7.2f, 10.1f, 21.6f, 4.0f, 198, 144);
                using (var faceShade = Lin(new RectangleF(5.0f, 18.4f, 26.0f, 4.55f), Color.FromArgb(0, sk.Side), WithA(sk.Side, 0.34), 90f))
                    FillRound(g, faceShade, new RectangleF(5.0f, 18.4f, 26.0f, 4.55f), 3.25f);
                // 右侧控制面板
                using (var panel = Lin(new RectangleF(21.0f, 12.4f, 8.2f, 1.85f), Color.FromArgb(120, 66, 82, 108), sk.Deep, 90f))
                    FillRound(g, panel, 21.0f, 12.4f, 8.2f, 1.85f, 0.92f);
                // 状态 LED
                Color ledC = sk.Low ? Color.FromArgb(255, 164, 78) : Lighten(sk.Acc, 0.2);
                if (on) Glow(g, 22.55f, 13.32f, 2.1f, 1.3f, ledC, 0.55 * ledPulse);
                FillCircle(g, WithA(ledC, on ? 0.55 + 0.45 * ledPulse : 0.32), 22.55f, 13.32f, 0.52f);
                FillCircle(g, WithA(Color.White, 0.52), 23.55f, 13.32f, 0.38f);
                FillCircle(g, WithA(Color.White, 0.34), 24.55f, 13.32f, 0.38f);
                // 左侧品牌/把手细线
                using (var grip = new Pen(WithA(sk.Edge, 0.34), 0.55f))
                    g.DrawLine(grip, 7.4f, 13.0f, 12.2f, 13.0f);

                // 出纸口（深色槽）
                var outSlot = new RectangleF(8.2f, 18.05f, 19.6f, 2.75f);
                using (var osb = Lin(outSlot, Color.FromArgb(255, 8, 12, 20), Color.FromArgb(255, 42, 56, 80), 90f))
                    FillRound(g, osb, outSlot, 1.37f);
                using (var osh = new Pen(WithA(sk.Acc, on ? 0.42 : 0.12), 0.5f))
                    g.DrawLine(osh, 10.2f, 18.45f, 25.8f, 18.45f);

                // 纸条：从出纸口滑出（裁剪到槽口以下），带版面内容、轻微垂落与悬停
                if (outP > 0.01)
                {
                    var clipSt = g.Save();
                    try
                    {
                        g.SetClip(new RectangleF(7.4f, 19.15f, 21.2f, 13.2f), CombineMode.Intersect);
                        float sw = 14.3f, sh = 10.9f;
                        float sx = 10.85f, syTop = 19.15f - sh + (float)(outP * sh);
                        // 悬停在完全吐出时轻轻浮动
                        float bob = (on && !hero && rawOut > 0.985) ? (float)(Math.Sin(t * Math.PI * 8) * 0.18) : 0f;
                        float rot = (float)(outP * 1.6);
                        var ps = RotateAt(g, sx + sw / 2f, 19.6f, rot);
                        try
                        {
                            var sheet = new RectangleF(sx, syTop + bob, sw, sh);
                            // 投影
                            SoftShadow(g, sheet.X + sw / 2f + 0.4f, sheet.Bottom - 0.6f, sw * 0.62f, 2.2f, 0.5);
                            using (var sb = TriLin(sheet, Color.White, Color.FromArgb(255, 244, 248, 253), Color.FromArgb(255, 208, 220, 238), 90f, 0.55f))
                                FillRound(g, sb, sheet, 0.9f);
                            using (var sp = new Pen(Fade(sk.Edge, 0.58), 0.45f)) DrawRound(g, sp, sheet, 0.9f);
                            // 顶部折线高光
                            using (var hl = new Pen(Color.White, 0.55f)) g.DrawLine(hl, sheet.X + 1.2f, sheet.Y + 0.65f, sheet.Right - 1.2f, sheet.Y + 0.65f);
                            // 已打印版面：类别色标题条 + 右图块 + 3 行文字
                            using (var hb = Lin(new RectangleF(sheet.X + 1.4f, sheet.Y + 1.45f, 4.4f, 1.15f), Lighten(sk.Acc, 0.25), Darken(sk.Acc, 0.15), 0f))
                                FillRound(g, hb, sheet.X + 1.4f, sheet.Y + 1.45f, 4.4f, 1.15f, 0.56f);
                            using (var ph = Lin(new RectangleF(sheet.X + 9.55f, sheet.Y + 1.35f, 3.35f, 3.4f), WithA(sk.Acc, 0.62), WithA(Mix(sk.Acc, Color.FromArgb(150, 130, 255), 0.5), 0.36), 90f))
                                FillRound(g, ph, sheet.X + 9.55f, sheet.Y + 1.35f, 3.35f, 3.4f, 0.62f);
                            using (var ink = new SolidBrush(Color.FromArgb(165, 104, 118, 142)))
                            {
                                FillRound(g, ink, new RectangleF(sheet.X + 1.4f, sheet.Y + 3.55f, 6.8f, 0.72f), 0.36f);
                                FillRound(g, ink, new RectangleF(sheet.X + 1.4f, sheet.Y + 5.05f, 5.7f, 0.68f), 0.34f);
                                FillRound(g, ink, new RectangleF(sheet.X + 1.4f, sheet.Y + 6.5f, 4.2f, 0.62f), 0.31f);
                                using (var ink2 = new SolidBrush(Color.FromArgb(86, 108, 122, 146)))
                                {
                                    FillRound(g, ink2, new RectangleF(sheet.X + 1.4f, sheet.Y + 8.55f, 9.2f, 0.56f), 0.28f);
                                    FillRound(g, ink2, new RectangleF(sheet.X + 1.4f, sheet.Y + 9.45f, 5.3f, 0.52f), 0.26f);
                                }
                            }
                        }
                        finally { g.Restore(ps); }
                    }
                    finally { g.Restore(clipSt); }
                }

                // 机身前沿下沿高光（压在纸上面，形成“从槽里吐出来”的遮挡关系）
                using (var lip = new Pen(Color.FromArgb(150, 255, 255, 255), 0.5f))
                    g.DrawLine(lip, 8.8f, 20.72f, 27.2f, 20.72f);
                using (var under = new Pen(Fade(sk.Edge, 0.55), 0.5f))
                    g.DrawArc(under, 6.0f, 19.6f, 24.0f, 5.0f, 24, 132);
            }
            finally { g.Restore(st); }

            // 网络打印机：右上 Wi-Fi 弧逐层点亮
            if (network)
            {
                float cx = 29.6f, cy = 7.9f;
                FillCircle(g, sk.On ? WithA(Lighten(sk.Acc, 0.25), 0.95) : Color.FromArgb(150, 160, 172), cx, cy, 0.85f);
                for (int i = 0; i < 3; i++)
                {
                    double ph = on && !hero ? (0.5 + 0.5 * Math.Sin(t * Math.PI * 2 * 1.5 - i * 0.9)) : (0.72 + 0.18 * (2 - i));
                    float rr = 2.25f + i * 1.55f;
                    double a = sk.On ? (0.32 + 0.68 * ph) : 0.26;
                    using (var pen = new Pen(WithA(sk.On ? Lighten(sk.Acc, 0.18) : Color.FromArgb(150, 160, 172), a), 1.05f))
                    {
                        pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                        g.DrawArc(pen, new RectangleF(cx - rr, cy - rr, rr * 2f, rr * 2f), 188, 84);
                    }
                }
            }
        }

        // ═════════════════════════ 7. 键盘 ═════════════════════════
        // 专属动作：RGB 背光波从左扫到右，光峰经过的键帽被压下并亮起（不旋转、不位移整个图标）。
        private static void DrawKeyboard(Graphics g, double t, bool hero, Skin sk)
        {
            bool on = sk.On;
            if (hero) t = 0.285;
            float bob = on && !hero ? (float)(0.28 * Math.Sin(t * Math.PI * 4)) : 0f;

            SoftShadow(g, 18f, 30.6f, 14.2f, 2.2f, on ? 0.52 : 0.38);

            var st = g.Save();
            try
            {
                g.TranslateTransform(0f, bob);
                // 底座厚度（下沉层）
                var baseR = new RectangleF(2.8f, 12.25f, 30.4f, 16.8f);
                using (var bb = Lin(baseR, Color.FromArgb(255, 134, 154, 188), Color.FromArgb(255, 64, 80, 110), 90f))
                    FillRound(g, bb, baseR, 3.7f);
                using (var bpen = new Pen(Fade(sk.Edge, 0.62), 0.55f)) DrawRound(g, bpen, baseR, 3.7f);
                // 顶面
                var topR = new RectangleF(2.8f, 10.5f, 30.4f, 17.2f);
                Porcelain(g, topR, 3.7f, sk, 1, 1.1);
                using (var rim = new Pen(WithA(sk.Acc, on ? 0.32 : 0.10), 0.55f)) DrawRound(g, rim, topR.X + 0.55f, topR.Y + 0.55f, topR.Width - 1.1f, topR.Height - 1.1f, 3.25f);
                // 状态灯
                double led = on ? (0.55 + 0.45 * (0.5 + 0.5 * Math.Sin(t * Math.PI * 4))) : 0.25;
                Glow(g, 6.0f, 11.35f, 1.9f, 1.1f, sk.Acc, 0.45 * led);
                FillCircle(g, WithA(Lighten(sk.Acc, 0.25), on ? 0.95 : 0.3), 6.0f, 11.4f, 0.42f);
                FillCircle(g, WithA(sk.Edge, 0.45), 29.6f, 11.4f, 0.36f);
                FillCircle(g, WithA(sk.Edge, 0.45), 28.5f, 11.4f, 0.36f);

                // 键帽：3 行 × 7 列 + 底行（2 键 + 空格 + 2 键）
                float kx = 4.5f, ky = 12.45f, kw = 3.25f, gap = 0.72f;
                int cols = 7, rows = 3;
                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        float x = kx + c * (kw + gap);
                        float y = ky + r * (kw + gap);
                        DrawKeyCap(g, x, y, kw, kw, c, r, t, on, hero, sk);
                    }
                }
                // 底行：左右各 2 键 + 中间空格
                float by = ky + rows * (kw + gap) - 0.1f;
                for (int c = 0; c < 2; c++) DrawKeyCap(g, kx + c * (kw + gap), by, kw, kw, c, 3, t, on, hero, sk);
                float spX = kx + 2 * (kw + gap);
                float spW = kw * 3 + gap * 2;
                DrawKeyCap(g, spX, by, spW, kw, 3.5f, 3, t, on, hero, sk);
                for (int c = 0; c < 2; c++) DrawKeyCap(g, kx + (5 + c) * (kw + gap), by, kw, kw, 5 + c, 3, t, on, hero, sk);
            }
            finally { g.Restore(st); }
        }

        private static void DrawKeyCap(Graphics g, float x, float y, float w, float h, float col, int row, double t, bool on, bool hero, Skin sk)
        {
            double wave = on && !hero ? 0.5 + 0.5 * Math.Sin(t * Math.PI * 2 * 1.35 - col * 0.98 - row * 0.52)
                                       : (hero ? 0.5 + 0.5 * Math.Sin(0.285 * Math.PI * 2 * 1.35 - col * 0.98 - row * 0.52) : 0);
            double lit = Math.Pow(Clamp01(wave), 4.4) * 1.18;
            if (lit > 1) lit = 1;
            float press = (float)(lit * 0.44);
            float rr = h < 3.5f ? 0.78f : 0.9f;
            var key = new RectangleF(x, y + press - (float)(lit * 0.12), w, h - 0.35f);
            // 键帽底座阴影
            using (var sh = new SolidBrush(Color.FromArgb((int)(68 + 40 * lit), 12, 17, 27)))
                FillRound(g, sh, new RectangleF(x + 0.05f, key.Y + 0.42f, w, key.Height), rr);
            if (on && lit > 0.32)
            {
                Glow(g, x + w / 2f, key.Y + h / 2f, w * 0.78f + 1.1f, h * 0.72f + 1.1f, sk.Acc, 0.60 * lit);
            }
            Color top = Mix(Color.FromArgb(255, 60, 76, 102), Lighten(sk.Acc, 0.18), on ? lit * 0.95 : 0);
            Color bot = Mix(Color.FromArgb(255, 18, 27, 43), Mix(sk.Acc, Color.FromArgb(255, 26, 38, 62), 0.2), on ? lit * 0.90 : 0);
            using (var kb = Lin(key, top, bot, 105f))
                FillRound(g, kb, key, rr);
            using (var kp = new Pen(WithA(Mix(sk.Edge, sk.Acc, lit * 0.5), 0.7), 0.34f))
                DrawRound(g, kp, key, rr);
            if (lit > 0.25)
            {
                using (var kh = new Pen(WithA(Color.White, 0.45 + 0.4 * lit), 0.38f))
                    g.DrawLine(kh, key.X + 0.8f, key.Y + 0.62f, key.Right - 0.8f, key.Y + 0.62f);
            }
        }

        // ═════════════════════════ 8. 鼠标 ═════════════════════════
        // 专属动作：鼠标沿小幅弧线滑动并轻微倾斜 → 滚轮滚动、底部灯带与侧键呼吸（不旋转整机）。
        private static void DrawMouse(Graphics g, double t, bool hero, Skin sk)
        {
            bool on = sk.On;
            if (hero) t = 0.24;
            float dx = on && !hero ? (float)(Math.Sin(t * Math.PI * 2) * 1.8) : (hero ? -1.2f : 0f);
            float dy = on && !hero ? (float)(Math.Cos(t * Math.PI * 2) * 0.65 - 0.65) : (hero ? -0.65f : 0f);
            float tilt = on && !hero ? (float)(Math.Sin(t * Math.PI * 2) * 4.6) : (hero ? -3.6f : 0f);
            double wheelPhase = on ? (hero ? 0.36 : (t * 2.0) % 1.0) : 0;
            double ledPulse = on ? (hero ? 0.95 : (0.55 + 0.45 * Math.Sin(t * Math.PI * 4))) : 0;

            SoftShadow(g, 18f, 32.2f, 8.9f, 2.0f, on ? 0.52 : 0.38);

            var st = g.Save();
            try
            {
                g.TranslateTransform(18f + dx, 18f + dy);
                g.RotateTransform(tilt);
                g.TranslateTransform(-18f, -18f);

                var body = new GraphicsPath();
                body.StartFigure();
                body.AddBezier(18f, 3.75f, 23.3f, 3.75f, 26.55f, 7.9f, 26.55f, 14.2f);
                body.AddBezier(26.55f, 14.2f, 26.55f, 21.4f, 25.2f, 31.15f, 18f, 31.15f);
                body.AddBezier(18f, 31.15f, 10.8f, 31.15f, 9.45f, 21.4f, 9.45f, 14.2f);
                body.AddBezier(9.45f, 14.2f, 9.45f, 7.9f, 12.7f, 3.75f, 18f, 3.75f);
                body.CloseFigure();
                try
                {
                    var bounds = new RectangleF(9.0f, 3.5f, 18.0f, 28.0f);
                    PorcelainPath(g, body, bounds, sk, 1, 1.12);
                    var sc = g.Save();
                    try
                    {
                        g.SetClip(body, CombineMode.Intersect);
                        // 右侧冷影，增强立体感
                        using (var sh = Lin(new RectangleF(18.0f, 4.0f, 9.0f, 27.4f), Color.FromArgb(0, sk.Side), WithA(sk.Side, 0.62), 0f))
                            g.FillRectangle(sh, 18.0f, 4.0f, 9.0f, 27.4f);
                        // 左侧窄反光
                        using (var hl = Lin(new RectangleF(10.4f, 6.0f, 2.2f, 22.0f), Color.FromArgb(120, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 0f))
                            g.FillRectangle(hl, 10.4f, 6.0f, 2.2f, 22.0f);
                        // 底部灯带光晕
                        Glow(g, 18f, 27.0f, 7.2f, 4.2f, sk.Acc, on ? 0.32 * ledPulse : 0.04);
                    }
                    finally { g.Restore(sc); }
                    using (var bp = new Pen(WithA(sk.Acc, on ? 0.36 : 0.12), 0.72f)) g.DrawPath(bp, body);
                    // 按键分缝：中线和横向弧线
                    using (var seam = new Pen(Fade(sk.Edge, 0.78), 0.66f))
                    {
                        g.DrawLine(seam, 18f, 4.15f, 18f, 11.85f);
                        g.DrawBezier(seam, 9.85f, 12.25f, 13.2f, 13.05f, 22.8f, 13.05f, 26.15f, 12.25f);
                    }
                    using (var sgl = new Pen(Color.FromArgb(140, 255, 255, 255), 0.45f))
                    {
                        g.DrawLine(sgl, 10.3f, 8.2f, 10.3f, 11.8f);
                        g.DrawLine(sgl, 25.7f, 8.2f, 25.7f, 11.8f);
                    }
                }
                finally { body.Dispose(); }

                // 左侧双键
                for (int i = 0; i < 2; i++)
                {
                    var sb = new RectangleF(8.75f, 15.7f + i * 3.1f, 1.35f, 2.35f);
                    using (var sbb = Lin(sb, Mix(sk.Mid, sk.Acc, on ? 0.35 : 0f), sk.Side, 0f))
                        FillRound(g, sbb, sb, 0.68f);
                    using (var ssp = new Pen(Fade(sk.Edge, 0.55), 0.38f)) DrawRound(g, ssp, sb, 0.68f);
                }
                // 拇指托弧线
                using (var tg = new Pen(WithA(sk.Edge, 0.35), 0.5f))
                    g.DrawArc(tg, 9.9f, 14.8f, 5.4f, 12.0f, 100, 72);

                // 滚轮井 + 滚轮（滚动时轮面刻度移动）
                var well = new RectangleF(16.0f, 6.7f, 4.0f, 5.9f);
                using (var wb = Lin(well, Color.FromArgb(255, 8, 12, 20), Color.FromArgb(255, 34, 47, 70), 90f))
                    FillRound(g, wb, well, 1.8f);
                if (on) Glow(g, 18f, 9.55f, 3.4f, 4.2f, sk.Acc, 0.34 * ledPulse);
                var wheel = new RectangleF(16.85f, 7.3f, 2.3f, 4.7f);
                using (var whp = Round(wheel, 1.05f))
                {
                    using (var wbr = Lin(wheel, Lighten(sk.Acc, 0.42), Mix(sk.Acc, sk.Deep, 0.28), 90f)) g.FillPath(wbr, whp);
                    var wc = g.Save();
                    try
                    {
                        g.SetClip(whp, CombineMode.Intersect);
                        using (var tick = new Pen(Color.FromArgb(120, 10, 15, 24), 0.5f))
                        {
                            for (int i = 0; i < 3; i++)
                            {
                                float yy = wheel.Y - 1.0f + (float)(((wheelPhase + i * 0.333) % 1.0) * (wheel.Height + 1.4f));
                                g.DrawLine(tick, wheel.X + 0.1f, yy, wheel.Right - 0.1f, yy);
                            }
                        }
                    }
                    finally { g.Restore(wc); }
                    using (var wp = new Pen(WithA(sk.Edge, 0.6), 0.42f)) g.DrawPath(wp, whp);
                }
                using (var wh = new Pen(Color.FromArgb(170, 255, 255, 255), 0.42f))
                    g.DrawLine(wh, 17.35f, 8.15f, 17.35f, 10.8f);

                // 底部灯带与传感器
                using (var strip = new Pen(WithA(Lighten(sk.Acc, 0.3), on ? 0.62 + 0.38 * ledPulse : 0.2), 1.25f))
                {
                    strip.StartCap = LineCap.Round; strip.EndCap = LineCap.Round;
                    g.DrawBezier(strip, 12.9f, 27.9f, 15.2f, 29.45f, 20.8f, 29.45f, 23.1f, 27.9f);
                }
                FillCircle(g, WithA(sk.Edge, 0.55), 18f, 24.35f, 0.55f);
                TopGlint(g, 12.4f, 5.4f, 9.6f, 9.6f, 214, 76, 0.58, 0.58f);
            }
            finally { g.Restore(st); }
        }

        // ═════════════════════════ 9. 智能手表 ═════════════════════════
        // 专属动作：表带扣合滑入 → 表盘亮起 → 活动圆环从 0 合拢到 80% → 表冠轻转、环光呼吸。
        private static void DrawWatch(Graphics g, double t, bool hero, Skin sk)
        {
            bool on = sk.On;
            if (hero) t = 0.62;
            double strapIn = on && !hero ? EaseOutBack(Smooth(0.0, 0.22, t)) : 1;
            double wake = on && !hero ? Smooth(0.06, 0.22, t) : (hero ? 1 : 0);
            double ring = 0;
            if (on)
            {
                if (hero) ring = 0.80;
                else ring = 0.80 * EaseOutCubic(Smooth(0.10, 0.70, t)) * (1 - Smooth(0.92, 1.0, t));
            }
            double glowP = on ? (0.70 + 0.30 * Math.Sin(t * Math.PI * 4)) : 0;
            float lift = on && !hero ? (float)(-0.55 * Math.Sin(Math.PI * Clamp01(t / 0.72))) : 0f;
            float crownRot = on && !hero ? (float)(Math.Sin(t * Math.PI * 4) * 4.0) : 0f;

            SoftShadow(g, 18f, 33.4f, 6.8f, 1.5f, on ? 0.46 : 0.32);

            // 上下表带（下方表带扣入时从下往上滑入）
            float topY = 1.35f + lift;
            float botY = 26.35f + lift + (float)((1 - strapIn) * 2.2);
            DrawWatchStrap(g, new RectangleF(13.55f, topY, 8.9f, 7.6f), sk, on, false);
            DrawWatchStrap(g, new RectangleF(13.55f, botY, 8.9f, 8.4f), sk, on, true);
            // 表带连接处金属小扣
            using (var lug = Lin(new RectangleF(13.4f, 8.15f + lift, 9.2f, 1.8f), sk.Hi, sk.Lo, 0f))
                FillRound(g, lug, new RectangleF(13.4f, 8.2f + lift, 9.2f, 1.7f), 0.8f);

            var st = g.Save();
            try
            {
                g.TranslateTransform(0f, lift);
                // 表冠与侧键
                var cr = RotateAt(g, 27.35f, 14.6f, crownRot);
                try
                {
                    using (var cb = Lin(new RectangleF(26.25f, 12.35f, 2.45f, 4.7f), sk.Hi, sk.Lo, 0f))
                        FillRound(g, cb, new RectangleF(26.25f, 12.35f, 2.45f, 4.7f), 1.05f);
                    using (var cp = new Pen(Fade(sk.Edge, 0.6), 0.42f)) DrawRound(g, cp, new RectangleF(26.25f, 12.35f, 2.45f, 4.7f), 1.05f);
                    using (var ridge = new Pen(WithA(sk.Edge, 0.45), 0.38f))
                    {
                        g.DrawLine(ridge, 26.8f, 13.0f, 26.8f, 16.3f);
                        g.DrawLine(ridge, 27.45f, 12.9f, 27.45f, 16.4f);
                        g.DrawLine(ridge, 28.05f, 13.1f, 28.05f, 16.2f);
                    }
                }
                finally { g.Restore(cr); }
                using (var side = new LinearGradientBrush(new RectangleF(8.9f, 18.0f, 1.2f, 3.2f), sk.Mid, sk.Side, 0f))
                    FillRound(g, side, new RectangleF(8.95f, 18.0f, 1.15f, 3.2f), 0.55f);

                // 表壳（白瓷金属）
                var body = new RectangleF(8.85f, 7.45f, 18.3f, 20.9f);
                Porcelain(g, body, 6.35f, sk, 1, 1.15);
                using (var rim = new Pen(WithA(sk.Acc, on ? 0.34 : 0.12), 0.62f)) DrawRound(g, rim, body.X + 0.65f, body.Y + 0.65f, body.Width - 1.3f, body.Height - 1.3f, 5.75f);

                // 表盘屏幕
                var scr = new RectangleF(10.55f, 9.4f, 14.9f, 17.0f);
                using (var sp = Round(scr, 4.35f))
                {
                    using (var sb = Lin(scr, Color.FromArgb(255, 14, 21, 36), Color.FromArgb(255, 5, 9, 17), 90f)) g.FillPath(sb, sp);
                    var ss = g.Save();
                    try
                    {
                        g.SetClip(sp, CombineMode.Intersect);
                        if (wake > 0.01)
                        {
                            Glow(g, 18f, 17.6f, 8.8f, 9.4f, sk.Acc, 0.28 * wake);
                            // 外圈活动环（粗）
                            float cx = 18f, cy = 17.6f;
                            StrokeCircle(g, Color.FromArgb((int)(40 * wake), 255, 255, 255), cx, cy, 5.15f, 1.72f);
                            if (ring > 0.006)
                            {
                                using (var pen = new Pen(Lighten(sk.Acc, 0.12), 1.74f))
                                {
                                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                                    g.DrawArc(pen, cx - 5.15f, cy - 5.15f, 10.3f, 10.3f, -90f, (float)(360.0 * ring));
                                }
                                Glow(g, cx, cy, 7.4f, 7.4f, sk.Acc, 0.28 * wake * glowP);
                            }
                            // 中圈活动环
                            StrokeCircle(g, Color.FromArgb((int)(34 * wake), 255, 255, 255), cx, cy, 3.25f, 1.28f);
                            if (ring > 0.006)
                            {
                                using (var pen = new Pen(Mix(Color.White, sk.Acc, 0.22), 1.3f))
                                {
                                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                                    g.DrawArc(pen, cx - 3.25f, cy - 3.25f, 6.5f, 6.5f, -90f, (float)(330.0 * ring * 0.96));
                                }
                            }
                            // 内圈细环
                            double r3 = 0.62 + 0.38 * Math.Sin(t * Math.PI * 4 + 0.5);
                            using (var pen = new Pen(WithA(Mix(sk.Acc, Color.FromArgb(255, 255, 150, 190), 0.55), 0.86 * wake), 1.05f))
                            {
                                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                                g.DrawArc(pen, cx - 1.7f, cy - 1.7f, 3.4f, 3.4f, -90f, (float)(360.0 * r3));
                            }
                            FillCircle(g, WithA(Color.White, 0.78 * wake), cx, cy, 0.55f);
                            // 顶部时间占位双条
                            FillRound(g, new SolidBrush(Color.FromArgb((int)(210 * wake), 255, 255, 255)), new RectangleF(16.3f, 10.85f, 3.4f, 0.62f), 0.31f);
                        }
                        using (var gl = Lin(new RectangleF(10.7f, 9.5f, 6.6f, 9.2f), Color.FromArgb(34, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 55f))
                            g.FillRectangle(gl, 10.7f, 9.5f, 6.6f, 9.2f);
                    }
                    finally { g.Restore(ss); }
                    using (var sep = new Pen(Color.FromArgb(150, 8, 12, 20), 0.6f)) g.DrawPath(sep, sp);
                }
                TopGlint(g, 10.6f, 8.4f, 12.0f, 11.0f, 204, 66, 0.56, 0.55f);
            }
            finally { g.Restore(st); }
        }

        private static void DrawWatchStrap(Graphics g, RectangleF r, Skin sk, bool on, bool bottom)
        {
            using (var p = Round(r, 2.35f))
            {
                Color hi = on ? Color.FromArgb(255, 214, 225, 242) : Color.FromArgb(255, 198, 206, 220);
                Color mid = on ? Color.FromArgb(255, 158, 177, 206) : Color.FromArgb(255, 158, 168, 186);
                Color lo = on ? Color.FromArgb(255, 92, 112, 146) : Color.FromArgb(255, 108, 118, 136);
                using (var b = TriLin(r, hi, mid, lo, 90f, 0.48f)) g.FillPath(b, p);
                using (var pen = new Pen(Fade(sk.Edge, 0.6), 0.5f)) g.DrawPath(pen, p);
                var ss = g.Save();
                try
                {
                    g.SetClip(p, CombineMode.Intersect);
                    using (var line = new Pen(Color.FromArgb(58, 32, 44, 66), 0.45f))
                    {
                        g.DrawLine(line, r.X + 1.2f, r.Y + r.Height * 0.36f, r.Right - 1.2f, r.Y + r.Height * 0.36f);
                        g.DrawLine(line, r.X + 1.2f, r.Y + r.Height * 0.58f, r.Right - 1.2f, r.Y + r.Height * 0.58f);
                        g.DrawLine(line, r.X + 1.2f, r.Y + r.Height * 0.80f, r.Right - 1.2f, r.Y + r.Height * 0.80f);
                    }
                    using (var hl = new Pen(Color.FromArgb(72, 255, 255, 255), 0.5f))
                        g.DrawLine(hl, r.X + 2.0f, r.Y + 1.3f, r.X + 2.0f, r.Bottom - 1.3f);
                    if (bottom)
                    {
                        using (var ring = new Pen(WithA(sk.Acc, on ? 0.55 : 0.16), 0.65f))
                            g.DrawEllipse(ring, r.X + 1.6f, r.Y + 1.4f, r.Width - 3.2f, r.Height - 2.8f);
                    }
                }
                finally { g.Restore(ss); }
            }
        }

        // ═════════════════════════ 10. 外部存储 ═════════════════════════
        // 专属动作：整只 U 盘带弹性插入 → 容量窗从 0 涨到 82% → 高光扫过外壳 → 指示灯呼吸。
        private static void DrawStorage(Graphics g, double t, bool hero, Skin sk)
        {
            bool on = sk.On;
            if (hero) t = 0.78;
            double drop = on && !hero ? EaseOutBack(Smooth(0.01, 0.20, t)) : 1;
            float dy = on && !hero ? (float)(-2.3 * (1 - drop)) : 0f;
            double cap;
            if (!on) cap = 0;
            else if (hero) cap = 0.82;
            else cap = 0.82 * EaseOutCubic(Smooth(0.14, 0.70, t)) * (1 - Smooth(0.92, 1.0, t));
            double sweep = on ? (hero ? 0.62 : Clamp01((t - 0.60) / 0.28)) : -1;
            double ledPulse = on ? (hero ? 0.9 : (0.5 + 0.5 * Math.Sin(t * Math.PI * 6))) : 0;

            SoftShadow(g, 18f, 32.4f, 8.4f, 1.9f, on ? 0.52 : 0.36);

            var st = g.Save();
            try
            {
                g.TranslateTransform(0f, dy);
                // 顶部金属 USB-A 插头
                var conn = new RectangleF(13.65f, 2.35f, 8.7f, 8.9f);
                using (var cp = Round(conn, 1.35f))
                {
                    using (var cb = TriLin(conn, Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 198, 211, 230), Color.FromArgb(255, 129, 148, 178), 0f, 0.4f))
                        g.FillPath(cb, cp);
                    var cs = g.Save();
                    try
                    {
                        g.SetClip(cp, CombineMode.Intersect);
                        using (var brush = new Pen(Color.FromArgb(28, 255, 255, 255), 0.45f))
                        {
                            for (int i = 0; i < 4; i++) g.DrawLine(brush, conn.X + 1.2f + i * 1.9f, conn.Y, conn.X + 1.2f + i * 1.9f, conn.Bottom);
                        }
                        using (var hs = Lin(new RectangleF(conn.X, conn.Y, 2.3f, conn.Height), Color.FromArgb(140, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 0f))
                            g.FillRectangle(hs, conn.X, conn.Y, 2.3f, conn.Height);
                        // 插头双孔
                        var hole = new SolidBrush(sk.Deep);
                        FillRound(g, hole, new RectangleF(15.45f, 5.25f, 1.55f, 1.72f), 0.35f);
                        FillRound(g, hole, new RectangleF(19.0f, 5.25f, 1.55f, 1.72f), 0.35f);
                    }
                    finally { g.Restore(cs); }
                    using (var cpen = new Pen(Fade(sk.Edge, 0.62), 0.52f)) g.DrawPath(cpen, cp);
                }
                if (on)
                {
                    using (var tip = new Pen(WithA(Lighten(sk.Acc, 0.35), 0.88), 0.85f))
                    {
                        tip.StartCap = LineCap.Round; tip.EndCap = LineCap.Round;
                        g.DrawLine(tip, 15.2f, 3.15f, 20.8f, 3.15f);
                    }
                    Glow(g, 18f, 3.2f, 5.2f, 1.8f, sk.Acc, 0.30);
                }

                // U 盘主体（白瓷 + 侧边冷影）
                var body = new RectangleF(10.35f, 10.25f, 15.3f, 22.4f);
                Porcelain(g, body, 4.45f, sk, 1, 1.1);
                var bs = g.Save();
                try
                {
                    using (var bp = Round(body, 4.45f))
                    {
                        g.SetClip(bp, CombineMode.Intersect);
                        using (var rsh = Lin(new RectangleF(18.1f, 10.2f, 7.6f, 22.6f), Color.FromArgb(0, sk.Side), WithA(sk.Side, 0.55), 0f))
                            g.FillRectangle(rsh, 18.1f, 10.2f, 7.6f, 22.6f);
                        using (var lh = Lin(new RectangleF(11.7f, 12.2f, 1.8f, 16.4f), Color.FromArgb(130, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 0f))
                            FillRound(g, lh, new RectangleF(11.7f, 12.2f, 1.8f, 16.4f), 0.9f);
                        // 外壳斜向扫光
                        if (sweep >= 0 && sweep <= 1.001)
                        {
                            float sxp = body.X - 6.0f + (float)sweep * (body.Width + 12.0f);
                            using (var sw = Lin(new RectangleF(sxp, body.Y, 5.4f, body.Height), Color.FromArgb(0, 255, 255, 255), Color.FromArgb(95, 255, 255, 255), 0f))
                            {
                                var ss2 = g.Save();
                                try
                                {
                                    g.TranslateTransform(18f, 20f);
                                    g.RotateTransform(18f);
                                    g.TranslateTransform(-18f, -20f);
                                    g.FillRectangle(sw, sxp, body.Y - 2f, 5.4f, body.Height + 4f);
                                }
                                finally { g.Restore(ss2); }
                            }
                        }
                        // 外壳与插头接缝投影
                        using (var jn = Lin(new RectangleF(body.X, body.Y, body.Width, 2.4f), WithA(sk.Edge, 0.24), Color.FromArgb(0, sk.Edge), 90f))
                            g.FillRectangle(jn, body.X, body.Y, body.Width, 2.4f);
                    }
                }
                finally { g.Restore(bs); }
                using (var bp2 = new Pen(WithA(sk.Acc, on ? 0.32 : 0.12), 0.65f))
                    DrawRound(g, bp2, body.X + 0.6f, body.Y + 0.6f, body.Width - 1.2f, body.Height - 1.2f, 3.95f);

                // 状态 LED
                Color ledC = sk.Low ? Color.FromArgb(255, 168, 86) : Lighten(sk.Acc, 0.2);
                if (on) Glow(g, 22.2f, 13.0f, 2.2f, 1.5f, ledC, 0.52 * ledPulse);
                FillCircle(g, WithA(ledC, on ? 0.55 + 0.45 * ledPulse : 0.34), 22.2f, 13.0f, 0.52f);
                using (var lbl = new SolidBrush(WithA(sk.Edge, 0.32)))
                {
                    FillRound(g, lbl, new RectangleF(13.1f, 13.25f, 3.6f, 0.62f), 0.31f);
                }

                // 容量窗（深色玻璃槽 + 类别色填充，加高加亮让“填充过程”在 36px 也看得清）
                var win = new RectangleF(13.1f, 16.05f, 9.8f, 3.7f);
                using (var wpath = Round(win, 1.85f))
                {
                    using (var wb = Lin(win, Color.FromArgb(255, 6, 10, 18), Color.FromArgb(255, 30, 43, 64), 90f)) g.FillPath(wb, wpath);
                    var ws = g.Save();
                    try
                    {
                        g.SetClip(wpath, CombineMode.Intersect);
                        using (var track = new SolidBrush(Color.FromArgb(40, 255, 255, 255)))
                            FillRound(g, track, new RectangleF(win.X + 0.7f, win.Y + 0.85f, win.Width - 1.4f, win.Height - 1.7f), 1.0f);
                        float avail = win.Width - 1.4f;
                        float fw = (float)(avail * cap);
                        if (fw > 0.4f)
                        {
                            using (var fb = Lin(new RectangleF(win.X + 0.7f, win.Y, avail, win.Height), Lighten(sk.Acc, 0.48), Mix(sk.Acc, Color.FromArgb(255, 70, 140, 255), 0.32), 0f))
                                FillRound(g, fb, new RectangleF(win.X + 0.7f, win.Y + 0.85f, fw, win.Height - 1.7f), 1.0f);
                            using (var fh = new Pen(Color.FromArgb(190, 255, 255, 255), 0.42f))
                                g.DrawLine(fh, win.X + 1.15f, win.Y + 1.28f, win.X + 0.7f + fw - 0.55f, win.Y + 1.28f);
                        }
                    }
                    finally { g.Restore(ws); }
                    using (var wp = new Pen(Fade(sk.Edge, 0.65), 0.48f)) g.DrawPath(wp, wpath);
                }
                if (on) Glow(g, 18f, 17.9f, 6.2f, 2.8f, sk.Acc, 0.28);

                // 底部细刻线（放在窗口与挂绳孔之间偏左，不做对称“嘴形”）
                using (var ink = new SolidBrush(WithA(sk.Edge, 0.26)))
                    FillRound(g, ink, new RectangleF(13.1f, 22.2f, 5.4f, 0.62f), 0.31f);

                // 挂绳孔
                FillCircle(g, WithA(sk.Deep, 0.82), 18f, 29.1f, 1.3f);
                StrokeCircle(g, WithA(sk.Hi, 0.85), 18f, 29.1f, 1.3f, 0.55f);
                FillCircle(g, WithA(sk.Deep, 0.92), 18f, 29.1f, 0.78f);
                using (var lh2 = new Pen(Color.FromArgb(100, 255, 255, 255), 0.42f))
                    g.DrawArc(lh2, 13.2f, 11.4f, 9.6f, 9.6f, 206, 66);
            }
            finally { g.Restore(st); }
        }

        // ═════════════════════════ 11. 相机 ═════════════════════════
        // 专属动作：对焦环刻度旋转 → 光圈叶片呼吸开合 → 快门一闪、镜片星芒（不旋转整机）。
        private static void DrawCamera(Graphics g, double t, bool hero, Skin sk)
        {
            bool on = sk.On;
            if (hero) t = 0.50;
            float tilt = on && !hero ? (float)(1.7 * Math.Sin(t * Math.PI * 2)) : (hero ? -1.0f : 0f);
            float lift = on && !hero ? (float)(-0.4 * Math.Sin(Math.PI * Clamp01(t / 0.72))) : 0f;
            double open = on ? (hero ? 0.70 : 0.52 + 0.34 * Math.Sin(t * Math.PI * 2)) : 0.18;
            if (open < 0.12) open = 0.12;
            if (open > 1) open = 1;
            double rot = on ? (hero ? 0.95 : t * Math.PI * 2 * 0.5) : 0;
            double flash = on ? (hero ? 0.62 : Bell(t, 0.555, 0.042)) : 0;
            double glowP = on ? (hero ? 0.85 : 0.62 + 0.38 * Math.Sin(t * Math.PI * 4 + 0.4)) : 0;

            SoftShadow(g, 18f, 31.1f, 13.0f, 2.2f, on ? 0.52 : 0.38);

            var st = g.Save();
            try
            {
                g.TranslateTransform(18f, 19f + lift);
                g.RotateTransform(tilt);
                g.TranslateTransform(-18f, -19f);

                // 背后：模式拨盘 + 取景器凸起
                using (var dial = Lin(new RectangleF(6.4f, 8.7f, 4.2f, 2.7f), sk.Hi, sk.Lo, 90f))
                    FillRound(g, dial, new RectangleF(6.4f, 8.8f, 4.2f, 2.6f), 0.95f);
                var hump = new RectangleF(11.0f, 6.6f, 11.2f, 6.6f);
                Porcelain(g, hump, 2.45f, sk, 1, 0.95);
                // 取景器玻璃
                var vf = new RectangleF(14.4f, 7.65f, 4.4f, 2.15f);
                using (var vfb = Lin(vf, Color.FromArgb(255, 38, 58, 92), Color.FromArgb(255, 7, 12, 22), 120f))
                    FillRound(g, vfb, vf, 0.72f);
                if (on) Glow(g, 16.6f, 8.72f, 2.2f, 1.5f, sk.Acc, 0.42 * glowP);
                using (var vfp = new Pen(Fade(sk.Edge, 0.65), 0.45f)) DrawRound(g, vfp, vf, 0.72f);

                // 快门按钮（右上，突出机身）
                var shutter = new RectangleF(23.0f, 8.25f, 4.5f, 2.7f);
                using (var shb = Lin(shutter, sk.Hi, sk.Lo, 90f)) FillRound(g, shb, shutter, 1.3f);
                using (var shp = new Pen(Fade(sk.Edge, 0.62), 0.45f)) DrawRound(g, shp, shutter, 1.3f);
                if (on)
                {
                    Color sc = sk.Low ? Color.FromArgb(255, 168, 84) : Lighten(sk.Acc, 0.15);
                    using (var sb = new Pen(WithA(sc, 0.72 + 0.25 * glowP), 0.62f))
                        g.DrawLine(sb, shutter.X + 1.1f, shutter.Y + 0.8f, shutter.Right - 1.1f, shutter.Y + 0.8f);
                    if (flash > 0.05) Glow(g, 25.2f, 9.2f, 3.6f, 2.8f, Color.White, 0.55 * flash);
                }

                // 机身
                var body = new RectangleF(4.4f, 10.55f, 27.2f, 17.5f);
                Porcelain(g, body, 4.9f, sk, 1, 1.12);
                var bs = g.Save();
                try
                {
                    using (var bp = Round(body, 4.9f))
                    {
                        g.SetClip(bp, CombineMode.Intersect);
                        // 右侧握柄（深色蒙皮）
                        var grip = new RectangleF(24.6f, 10.9f, 7.0f, 17.0f);
                        using (var gb = Lin(grip, Color.FromArgb(255, 84, 102, 132), Color.FromArgb(255, 22, 31, 48), 90f))
                            FillRound(g, gb, grip, 2.75f);
                        using (var gl = new Pen(WithA(Color.White, 0.14), 0.45f))
                        {
                            for (int i = 0; i < 5; i++) g.DrawLine(gl, grip.X + 1.2f + i * 1.15f, grip.Y + 1.2f, grip.X + 1.2f + i * 1.15f, grip.Bottom - 1.2f);
                        }
                        using (var edge = new Pen(WithA(sk.Edge, 0.38), 0.55f)) g.DrawLine(edge, 24.55f, 11.2f, 24.55f, 27.6f);
                        // 机身顶部高光
                        using (var top = Lin(new RectangleF(4.6f, 10.8f, 27.0f, 4.0f), Color.FromArgb(100, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                            g.FillRectangle(top, 4.6f, 10.8f, 27.0f, 4.0f);
                    }
                }
                finally { g.Restore(bs); }
                using (var rim = new Pen(WithA(sk.Acc, on ? 0.30 : 0.10), 0.62f))
                    DrawRound(g, rim, body.X + 0.6f, body.Y + 0.6f, body.Width - 1.2f, body.Height - 1.2f, 4.35f);
                // 对焦辅助灯 + 麦克风孔
                FillCircle(g, on ? WithA(Lighten(sk.Acc, 0.3), 0.88) : Color.FromArgb(80, 90, 105, 124), 7.5f, 13.5f, 0.72f);
                if (on) Glow(g, 7.5f, 13.5f, 2.0f, 2.0f, sk.Acc, 0.4 * glowP);
                FillCircle(g, WithA(sk.Edge, 0.55), 7.5f, 16.15f, 0.42f);
                FillCircle(g, WithA(sk.Edge, 0.55), 7.5f, 17.55f, 0.42f);

                // 镜头
                DrawCameraLens(g, 17.1f, 19.2f, open, rot, flash, glowP, sk, on);

                // 快门白闪点（机身右上小星芒）
                if (flash > 0.06)
                {
                    float fx = 25.4f, fy = 9.15f;
                    Glow(g, fx, fy, 4.6f, 4.6f, Color.White, 0.7 * flash);
                    using (var pen = new Pen(Color.FromArgb((int)(230 * Math.Min(1, flash * 1.3)), 255, 255, 255), 0.72f))
                    {
                        pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                        float l = 2.6f * (float)Math.Min(1.0, flash * 1.2);
                        g.DrawLine(pen, fx - l, fy, fx + l, fy);
                        g.DrawLine(pen, fx, fy - l, fx, fy + l);
                    }
                }
            }
            finally { g.Restore(st); }
        }

        private static void DrawCameraLens(Graphics g, float cx, float cy, double open, double rot, double flash, double glowP, Skin sk, bool on)
        {
            // 外圈金属镜筒（白瓷金属渐变）
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(cx - 7.35f, cy - 7.35f, 14.7f, 14.7f);
                using (var br = new LinearGradientBrush(new RectangleF(cx - 7.35f, cy - 7.35f, 14.7f, 14.7f),
                           Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 112, 132, 164), 128f))
                    g.FillPath(br, path);
            }
            StrokeCircle(g, Fade(sk.Edge, 0.62), cx, cy, 7.35f, 0.55f);
            // 对焦环刻度（旋转）
            for (int i = 0; i < 16; i++)
            {
                double a = rot + i * Math.PI * 2 / 16.0;
                float r1 = 6.55f, r2 = 7.22f;
                using (var pen = new Pen(WithA(sk.Edge, i % 4 == 0 ? 0.55 : 0.3), i % 4 == 0 ? 0.62f : 0.46f))
                {
                    pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                    g.DrawLine(pen, cx + (float)Math.Cos(a) * r1, cy + (float)Math.Sin(a) * r1,
                                   cx + (float)Math.Cos(a) * r2, cy + (float)Math.Sin(a) * r2);
                }
            }
            // 深色镜筒内壁
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(cx - 6.25f, cy - 6.25f, 12.5f, 12.5f);
                using (var br = new LinearGradientBrush(new RectangleF(cx - 6.25f, cy - 6.25f, 12.5f, 12.5f),
                           Color.FromArgb(255, 52, 68, 96), Color.FromArgb(255, 4, 7, 14), 115f))
                    g.FillPath(br, path);
            }
            // 品牌/类别色细环
            if (on) Glow(g, cx, cy, 6.3f, 6.3f, sk.Acc, 0.25 * glowP);
            StrokeCircle(g, WithA(sk.Acc, on ? 0.72 : 0.2), cx, cy, 5.5f, 0.7f);

            // 镜片玻璃
            using (var glass = new GraphicsPath())
            {
                glass.AddEllipse(cx - 5.0f, cy - 5.0f, 10.0f, 10.0f);
                g.FillPath(new LinearGradientBrush(new RectangleF(cx - 5.0f, cy - 5.0f, 10.0f, 10.0f),
                    Color.FromArgb(255, 68, 104, 158), Color.FromArgb(255, 8, 15, 28), 142f), glass);
                var gs = g.Save();
                try
                {
                    g.SetClip(glass, CombineMode.Intersect);
                    // 深蓝紫镀膜反光
                    Glow(g, cx + 1.8f, cy + 2.0f, 4.6f, 4.6f, Color.FromArgb(255, 124, 104, 255), 0.44);
                    Glow(g, cx - 1.6f, cy - 1.8f, 3.8f, 3.8f, sk.Acc, 0.42);
                    if (on)
                    {
                        Glow(g, cx, cy, 4.2f, 4.2f, sk.Acc, 0.24 + 0.26 * open);
                    }

                    // 光圈叶片：6 片围绕中央通光孔
                    float holeR = 0.85f + (float)open * 2.0f;
                    float bladeR = 4.95f;
                    float bladeRot = (float)(rot * 0.7);
                    using (var bp = new Pen(Color.FromArgb(128, 8, 13, 24), 0.58f))
                    {
                        bp.StartCap = LineCap.Round; bp.EndCap = LineCap.Round;
                        for (int k = 0; k < 6; k++)
                        {
                            double a0 = bladeRot + k * Math.PI * 2 / 6.0;
                            double a1 = a0 + 0.72;
                            var p0 = new PointF(cx + (float)Math.Cos(a0) * holeR, cy + (float)Math.Sin(a0) * holeR);
                            var p1 = new PointF(cx + (float)Math.Cos(a1) * bladeR, cy + (float)Math.Sin(a1) * bladeR);
                            g.DrawLine(bp, p0, p1);
                        }
                    }
                    // 通光孔
                    using (var hp = new GraphicsPath())
                    {
                        hp.AddEllipse(cx - holeR, cy - holeR, holeR * 2f, holeR * 2f);
                        using (var hb = new LinearGradientBrush(new RectangleF(cx - holeR, cy - holeR, Math.Max(0.5f, holeR * 2f), Math.Max(0.5f, holeR * 2f)),
                                   Color.FromArgb(255, 36, 60, 102), Color.FromArgb(255, 4, 8, 16), 120f))
                            g.FillPath(hb, hp);
                        if (on) StrokeCircle(g, WithA(Lighten(sk.Acc, 0.3), 0.55 * open), cx, cy, holeR * 0.92f, 0.5f);
                    }
                    // 镜片高光（月牙 + 点）
                    using (var hl = new Pen(Color.FromArgb(195, 255, 255, 255), 0.82f))
                    {
                        hl.StartCap = LineCap.Round; hl.EndCap = LineCap.Round;
                        g.DrawArc(hl, cx - 4.15f, cy - 4.15f, 8.3f, 8.3f, 202, 76);
                    }
                    using (var hl2 = new Pen(WithA(Lighten(sk.Acc, 0.4), 0.65), 0.55f))
                    {
                        hl2.StartCap = LineCap.Round; hl2.EndCap = LineCap.Round;
                        g.DrawArc(hl2, cx - 3.55f, cy - 3.55f, 7.1f, 7.1f, 22, 60);
                    }
                    FillCircle(g, Color.FromArgb(205, 255, 255, 255), cx - 2.45f, cy - 2.55f, 0.58f);
                    if (flash > 0.08)
                    {
                        // 镜片星芒
                        float fx = cx - 1.9f, fy = cy - 2.1f;
                        float l = 2.6f * (float)Math.Min(1.0, flash * 1.1);
                        Glow(g, fx, fy, 3.6f, 3.6f, Color.White, 0.7 * flash);
                        using (var stp = new Pen(Color.FromArgb((int)(235 * flash), 255, 255, 255), 0.62f))
                        {
                            stp.StartCap = LineCap.Round; stp.EndCap = LineCap.Round;
                            g.DrawLine(stp, fx - l, fy, fx + l, fy);
                            g.DrawLine(stp, fx, fy - l, fx, fy + l);
                        }
                    }
                }
                finally { g.Restore(gs); }
                using (var ep = new Pen(Color.FromArgb(160, 6, 10, 18), 0.62f)) g.DrawPath(ep, glass);
            }
        }

        // ═════════════════════════ 12. USB 通用 ═════════════════════════
        // 专属动作：USB-C 插头带线插入回弹 → 数据光点沿线缆向设备端流动 → 插头与机身 LED 呼吸。
        private static void DrawUsb(Graphics g, double t, bool hero, Skin sk)
        {
            bool on = sk.On;
            if (hero) t = 0.50;
            double settle = on && !hero ? EaseOutBack(Smooth(0.0, 0.20, t)) : 1;
            float dy = on && !hero ? (float)(-1.6 * (1 - settle)) : 0f;
            float tilt = on && !hero ? (float)(-2.8 * Math.Sin(t * Math.PI * 2) * Smooth(0.05, 0.2, t)) : 0f;
            double glowP = on ? (hero ? 0.9 : 0.55 + 0.45 * Math.Sin(t * Math.PI * 4)) : 0;
            PointF p0 = new PointF(18f, 18.45f), p1 = new PointF(18f, 27.0f), p2 = new PointF(27.4f, 24.2f), p3 = new PointF(25.3f, 32.1f);

            SoftShadow(g, 19.0f, 32.6f, 8.8f, 1.9f, on ? 0.48 : 0.34);

            var st = g.Save();
            try
            {
                // 线缆先画（在机身后面）
                using (var cpath = new GraphicsPath())
                {
                    cpath.AddBezier(p0, p1, p2, p3);
                    using (var cb = new Pen(Mix(sk.Lo, sk.Side, 0.35), 2.65f))
                    {
                        cb.StartCap = LineCap.Round; cb.EndCap = LineCap.Round; cb.LineJoin = LineJoin.Round;
                        g.DrawPath(cb, cpath);
                    }
                    using (var ch = new Pen(Color.FromArgb(150, 255, 255, 255), 0.72f))
                    {
                        ch.StartCap = LineCap.Round; ch.EndCap = LineCap.Round;
                        g.DrawBezier(ch, p0.X - 0.55f, p0.Y + 0.4f, p1.X - 0.55f, p1.Y, p2.X - 0.3f, p2.Y - 0.5f, p3.X - 0.4f, p3.Y - 0.5f);
                    }
                    using (var ce = new Pen(Fade(sk.Edge, 0.5), 0.45f))
                    {
                        ce.StartCap = LineCap.Round; ce.EndCap = LineCap.Round;
                        g.DrawBezier(ce, p0.X + 1.15f, p0.Y + 0.5f, p1.X + 1.15f, p1.Y, p2.X + 1.15f, p2.Y + 0.15f, p3.X + 1.1f, p3.Y - 0.3f);
                    }
                    // 数据脉冲光点（沿贝塞尔曲线流动）
                    if (on)
                    {
                        for (int i = 0; i < 2; i++)
                        {
                            double u = hero ? (0.28 + i * 0.42) : ((t * 1.45 + i * 0.5) % 1.0);
                            PointF pt = Bez(p0, p1, p2, p3, u);
                            double fade = Math.Sin(Math.PI * u);
                            Glow(g, pt.X, pt.Y, 3.0f, 3.0f, sk.Acc, 0.82 * fade);
                            FillCircle(g, WithA(Lighten(sk.Acc, 0.5), 0.98 * fade), pt.X, pt.Y, 0.95f);
                        }
                    }
                }

                g.TranslateTransform(0f, dy);
                var plugSt = RotateAt(g, 18f, 12.6f, tilt);
                try
                {
                    // 白瓷机身（更紧凑的短胶囊，区别于麦克风/插头造型）
                    var head = new RectangleF(12.3f, 9.6f, 11.4f, 6.55f);
                    Porcelain(g, head, 3.0f, sk, 1, 1.05);
                    using (var hrim = new Pen(WithA(sk.Acc, on ? 0.45 : 0.12), 0.6f))
                        DrawRound(g, hrim, head.X + 0.55f, head.Y + 0.55f, head.Width - 1.1f, head.Height - 1.1f, 2.5f);
                    // 机身中部 LED
                    Glow(g, 18f, 12.85f, 2.6f, 1.9f, sk.Low ? Color.FromArgb(255, 168, 84) : sk.Acc, on ? 0.55 * glowP : 0.08);
                    FillCircle(g, sk.On ? WithA(sk.Low ? Color.FromArgb(255, 180, 96) : Lighten(sk.Acc, 0.25), 0.6 + 0.4 * glowP) : Color.FromArgb(116, 128, 148), 18f, 12.85f, 0.62f);
                    // 轻微纹理刻度
                    using (var rib = new Pen(WithA(sk.Edge, 0.34), 0.42f))
                    {
                        g.DrawLine(rib, 13.8f, 14.35f, 16.4f, 14.35f);
                        g.DrawLine(rib, 19.6f, 14.35f, 22.2f, 14.35f);
                    }

                    // USB-C 金属插头（更宽扁、标志性椭圆槽）
                    var conn = new RectangleF(13.6f, 2.35f, 8.8f, 8.7f);
                    using (var cp = Round(conn, 3.9f))
                    {
                        using (var cb = TriLin(conn, Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 198, 211, 230), Color.FromArgb(255, 124, 144, 174), 0f, 0.42f))
                            g.FillPath(cb, cp);
                        var cs = g.Save();
                        try
                        {
                            g.SetClip(cp, CombineMode.Intersect);
                            using (var hl = Lin(new RectangleF(conn.X + 0.85f, conn.Y + 0.6f, 1.6f, 7.6f), Color.FromArgb(170, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 0f))
                                g.FillRectangle(hl, conn.X + 0.85f, conn.Y + 0.6f, 1.6f, 7.6f);
                            // 插头端面槽（USB-C 椭圆孔）
                            using (var hole = Lin(new RectangleF(14.95f, 4.2f, 6.1f, 2.15f), Color.FromArgb(255, 8, 12, 20), Color.FromArgb(255, 42, 56, 80), 90f))
                                FillRound(g, hole, new RectangleF(14.95f, 4.2f, 6.1f, 2.15f), 1.07f);
                            using (var hp = new Pen(Color.FromArgb(160, 255, 255, 255), 0.38f))
                                g.DrawLine(hp, 15.9f, 4.9f, 20.1f, 4.9f);
                            // 金属屑/触点暗示（两颗小触点）
                            using (var dot = new SolidBrush(WithA(sk.Edge, 0.42)))
                            {
                                g.FillEllipse(dot, 15.9f, 7.55f, 0.75f, 0.75f);
                                g.FillEllipse(dot, 19.4f, 7.55f, 0.75f, 0.75f);
                            }
                            if (on)
                            {
                                using (var tg = new Pen(WithA(Lighten(sk.Acc, 0.25), 0.55 + 0.4 * glowP), 0.85f))
                                    g.DrawLine(tg, 14.95f, 3.1f, 21.05f, 3.1f);
                            }
                        }
                        finally { g.Restore(cs); }
                        using (var pen = new Pen(Fade(sk.Edge, 0.68), 0.55f)) g.DrawPath(pen, cp);
                    }
                    // 插头与机身之间的金属环
                    using (var collar = Lin(new RectangleF(12.85f, 9.45f, 10.3f, 1.4f), sk.Hi, sk.Side, 90f))
                        FillRound(g, collar, new RectangleF(12.85f, 9.5f, 10.3f, 1.32f), 0.66f);

                    // 尾部防折网尾（更短，收束到线缆）
                    var tail = new RectangleF(14.55f, 16.05f, 6.9f, 3.2f);
                    using (var tb = TriLin(tail, sk.Hi, sk.Mid, sk.Lo, 90f, 0.5f))
                        FillRound(g, tb, tail, 1.5f);
                    using (var tp = new Pen(Fade(sk.Edge, 0.6), 0.48f)) DrawRound(g, tp, tail, 1.5f);
                    using (var rib = new Pen(WithA(sk.Edge, 0.36), 0.42f))
                    {
                        g.DrawLine(rib, 15.8f, 16.85f, 15.8f, 18.45f);
                        g.DrawLine(rib, 17.3f, 16.85f, 17.3f, 18.45f);
                        g.DrawLine(rib, 18.7f, 16.85f, 18.7f, 18.45f);
                        g.DrawLine(rib, 20.2f, 16.85f, 20.2f, 18.45f);
                    }
                }
                finally { g.Restore(plugSt); }
            }
            finally { g.Restore(st); }
        }

        // ═════════════════════════ 13. 聚合 Hub（多设备批量接入）═════════════════════════
        // 专属动作：瓷质中枢弹出 → 三枚卫星节点依次弹出 → 轨道缓慢自转 + 数据脉冲沿臂流动。
        private static void DrawHub(Graphics g, double t, bool hero, Skin sk)
        {
            bool on = sk.On;
            if (hero) t = 0.55;
            double ang = on && !hero ? -Math.PI / 2 + t * Math.PI * 2 : (hero ? -Math.PI / 2 + 0.72 : -Math.PI / 2 + 0.72);
            double centerPop = on && !hero ? EaseOutBack(Smooth(0.0, 0.16, t)) * (1 - Smooth(0.94, 1.0, t)) : 1;
            if (centerPop < 0.4) centerPop = 0.4;

            SoftShadow(g, 18f, 31.2f, 11.8f, 2.2f, on ? 0.48 : 0.34);

            float cx = 18f, cy = 18.2f, rx = 11.3f, ry = 9.0f;
            // 轨道底环 + 两段流光弧
            using (var op = new Pen(WithA(sk.Acc, on ? 0.24 : 0.12), 0.72f))
                g.DrawEllipse(op, cx - rx, cy - ry, rx * 2f, ry * 2f);
            if (on)
            {
                using (var p1 = new Pen(WithA(sk.Acc, 0.62), 0.9f))
                {
                    p1.StartCap = LineCap.Round; p1.EndCap = LineCap.Round;
                    g.DrawArc(p1, cx - rx, cy - ry, rx * 2f, ry * 2f, (float)(ang * 180 / Math.PI), 48);
                }
                using (var p2 = new Pen(WithA(Lighten(sk.Acc, 0.3), 0.46), 0.85f))
                {
                    p2.StartCap = LineCap.Round; p2.EndCap = LineCap.Round;
                    g.DrawArc(p2, cx - rx, cy - ry, rx * 2f, ry * 2f, (float)(ang * 180 / Math.PI + 180), 36);
                }
            }

            // 三节点位置与弹出比例
            PointF[] nodes = new PointF[3];
            float[] scales = new float[3];
            for (int i = 0; i < 3; i++)
            {
                double a = ang + i * Math.PI * 2.0 / 3.0;
                nodes[i] = new PointF(cx + (float)Math.Cos(a) * rx, cy + (float)Math.Sin(a) * ry * 0.96f);
                if (on && !hero) scales[i] = (float)(EaseOutBack(Smooth(0.06 + i * 0.10, 0.28 + i * 0.10, t)) * (1 - Smooth(0.92, 1.0, t)));
                else scales[i] = 1f;
                if (!on) scales[i] = 0.86f;
            }

            // 连接臂 + 流动光点
            for (int i = 0; i < 3; i++)
            {
                if (scales[i] <= 0.05f) continue;
                PointF n = nodes[i];
                float dx = n.X - cx, dy = n.Y - cy;
                float len = (float)Math.Sqrt(dx * dx + dy * dy);
                if (len < 0.1f) continue;
                using (var arm = new Pen(WithA(sk.Acc, on ? 0.42 : 0.16), 0.95f))
                {
                    arm.StartCap = LineCap.Round; arm.EndCap = LineCap.Round;
                    g.DrawLine(arm, cx + dx / len * 5.4f, cy + dy / len * 5.4f, cx + dx / len * (len - 2.2f), cy + dy / len * (len - 2.2f));
                }
                if (on)
                {
                    double pu = hero ? (0.35 + i * 0.18) : (((t * 1.05 + i * 0.333) % 1.0) + 1.0) % 1.0;
                    float u = 0.36f + (float)pu * 0.50f;
                    float px = cx + dx * u, py = cy + dy * u;
                    Glow(g, px, py, 2.0f, 2.0f, sk.Acc, 0.62);
                    FillCircle(g, WithA(Color.White, 0.92), px, py, 0.58f);
                }
            }

            // 中枢：白瓷圆盘 + 深色核心
            float cr = 5.65f * (float)centerPop;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(cx - cr, cy - cr, cr * 2f, cr * 2f);
                using (var br = new PathGradientBrush(path))
                {
                    br.CenterPoint = new PointF(cx - cr * 0.32f, cy - cr * 0.38f);
                    br.CenterColor = sk.Hi;
                    br.SurroundColors = new[] { sk.Lo };
                    g.FillPath(br, path);
                }
            }
            StrokeCircle(g, Fade(sk.Edge, 0.64), cx, cy, cr, 0.6f);
            StrokeCircle(g, WithA(sk.Acc, on ? 0.55 : 0.18), cx, cy, cr - 0.85f, 0.62f);
            FillCircle(g, sk.Deep, cx, cy, cr * 0.58f);
            double pulse = on ? (hero ? 0.85 : 0.55 + 0.45 * Math.Sin(t * Math.PI * 4)) : 0.25;
            Glow(g, cx, cy, cr * 0.9f, cr * 0.9f, sk.Acc, 0.45 * pulse);
            FillCircle(g, WithA(Lighten(sk.Acc, 0.25), on ? 0.85 * pulse + 0.1 : 0.24), cx, cy, cr * 0.27f);
            using (var hlt = new Pen(Color.FromArgb(180, 255, 255, 255), 0.55f))
                g.DrawArc(hlt, cx - cr * 0.78f, cy - cr * 0.78f, cr * 1.56f, cr * 1.56f, 202, 70);

            // 三枚卫星节点（白瓷小球 + 类别色核心）
            for (int i = 0; i < 3; i++)
            {
                float s = scales[i];
                if (s <= 0.05f) continue;
                float nr = 2.65f * s;
                PointF n = nodes[i];
                Color nc = i == 0 ? sk.Acc : (i == 1 ? Mix(sk.Acc, Color.FromArgb(255, 255, 150, 206), 0.52) : Mix(sk.Acc, Color.FromArgb(255, 144, 232, 178), 0.48));
                Glow(g, n.X, n.Y, nr * 1.75f, nr * 1.75f, nc, on ? 0.20 : 0.06);
                using (var path = new GraphicsPath())
                {
                    path.AddEllipse(n.X - nr, n.Y - nr, nr * 2f, nr * 2f);
                    using (var br = new PathGradientBrush(path))
                    {
                        br.CenterPoint = new PointF(n.X - nr * 0.3f, n.Y - nr * 0.35f);
                        br.CenterColor = sk.Hi;
                        br.SurroundColors = new[] { sk.Lo };
                        g.FillPath(br, path);
                    }
                }
                StrokeCircle(g, Fade(sk.Edge, 0.62), n.X, n.Y, nr, 0.48f);
                FillCircle(g, sk.Deep, n.X, n.Y, nr * 0.58f);
                double np = on ? (hero ? 0.85 : 0.5 + 0.5 * Math.Sin(t * Math.PI * 2 - i * 1.1)) : 0.25;
                FillCircle(g, WithA(on ? nc : Color.FromArgb(150, 160, 172), 0.55 + 0.4 * np), n.X, n.Y, nr * 0.35f);
            }
        }

        // ═════════════════════════ 14. 通用设备 ═════════════════════════
        // 专属动作：核心光环呼吸 → 两圈信号涟漪从机身向外扩散 → 机身轻微悬浮。
        private static void DrawGeneric(Graphics g, double t, bool hero, Skin sk)
        {
            bool on = sk.On;
            if (hero) t = 0.55;
            float bob = on && !hero ? (float)(0.45 * Math.Sin(t * Math.PI * 2)) : 0f;
            double corePulse = on ? (hero ? 0.85 : 0.55 + 0.45 * Math.Sin(t * Math.PI * 2)) : 0.2;
            double gate = on && !hero ? Smooth(0.05, 0.20, t) * (1 - Smooth(0.90, 1.0, t)) : (hero ? 1 : 0);

            // 涟漪先画，位于机身之后
            if (gate > 0.02)
            {
                for (int i = 0; i < 2; i++)
                {
                    double wp = (((t * 1.0 + i * 0.5) % 1.0) + 1.0) % 1.0;
                    float ex = (float)wp * 4.2f;
                    double a = Math.Pow(1 - wp, 1.8) * 0.64 * gate;
                    var rr = new RectangleF(8.35f - ex, 8.0f - ex, 19.3f + ex * 2f, 20.7f + ex * 2f);
                    using (var pen = new Pen(WithA(sk.Acc, a), 1.0f)) DrawRound(g, pen, rr, 6.8f + ex * 0.7f);
                }
            }

            SoftShadow(g, 18f, 31.2f - bob, 8.8f, 1.9f, on ? 0.48 : 0.34);

            var st = g.Save();
            try
            {
                g.TranslateTransform(0f, -bob);
                // 底部接口小凸起（先画）
                var nub = new RectangleF(15.9f, 27.2f, 4.2f, 2.3f);
                Porcelain(g, nub, 1.1f, sk, 0.95, 0.8);
                // 机身边框/屏幕
                var body = new RectangleF(8.4f, 7.9f, 19.2f, 20.7f);
                Porcelain(g, body, 6.85f, sk, 1, 1.15);
                using (var rim = new Pen(WithA(sk.Acc, on ? 0.34 : 0.12), 0.62f))
                    DrawRound(g, rim, body.X + 0.6f, body.Y + 0.6f, body.Width - 1.2f, body.Height - 1.2f, 6.25f);

                // 深色玻璃核心
                var core = new RectangleF(11.9f, 11.25f, 12.2f, 12.2f);
                using (var cp = Round(core, 6.1f))
                {
                    using (var cb = Lin(core, Color.FromArgb(255, 40, 62, 100), Color.FromArgb(255, 7, 11, 20), 120f)) g.FillPath(cb, cp);
                    if (on) Glow(g, 18f, 17.35f, 7.4f, 7.4f, sk.Acc, 0.26 + 0.22 * corePulse);
                    StrokeCircle(g, WithA(sk.Acc, on ? 0.78 : 0.22), 18f, 17.35f, 4.35f, 1.2f);
                    StrokeCircle(g, Color.FromArgb(72, 255, 255, 255), 18f, 17.35f, 3.15f, 0.55f);
                    Glow(g, 18f, 17.35f, 3.2f, 3.2f, sk.Acc, on ? 0.55 * corePulse : 0.06);
                    FillCircle(g, sk.On ? WithA(Lighten(sk.Acc, 0.3), 0.65 + 0.32 * corePulse) : Color.FromArgb(140, 150, 168), 18f, 17.35f, 1.22f);
                    using (var gl = new Pen(Color.FromArgb(190, 255, 255, 255), 0.62f))
                        g.DrawArc(gl, 13.1f, 12.2f, 8.6f, 8.6f, 204, 64);
                    using (var ep = new Pen(Fade(sk.Edge, 0.68), 0.55f)) g.DrawPath(ep, cp);
                }
                // 顶部指示灯与底部状态条
                Color dotC = sk.On ? (sk.Low ? Color.FromArgb(255, 168, 84) : Lighten(sk.Acc, 0.25)) : Color.FromArgb(130, 142, 160);
                Glow(g, 18f, 9.75f, 2.0f, 1.3f, dotC, sk.On ? 0.42 : 0.06);
                FillCircle(g, WithA(dotC, sk.On ? 0.92 : 0.4), 18f, 9.75f, 0.52f);
                using (var bar = new Pen(WithA(sk.Acc, on ? 0.62 + 0.25 * corePulse : 0.18), 1.0f))
                {
                    bar.StartCap = LineCap.Round; bar.EndCap = LineCap.Round;
                    g.DrawLine(bar, 14.6f, 26.0f, 21.4f, 26.0f);
                }
                TopGlint(g, 10.6f, 8.9f, 12.0f, 11.0f, 206, 66, 0.55, 0.58f);
            }
            finally { g.Restore(st); }
        }
    }
}