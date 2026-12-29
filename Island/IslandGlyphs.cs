// File: Island/IslandGlyphs.cs
// ui179：岛内矢量图标系统。统一 24 栅格、圆头圆角单色描边、明确的几何语义；
// 所有动效只做“呼吸、旋转、收束、弹入”四类克制动作，不再使用方框描边、星号、三点占位。
using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace LDD
{
    internal static class IslandGlyphs
    {
        // ---------- 基础 ----------
        public static GraphicsPath RRect(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Min(rad * 2f, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        static Pen Stroke(Color c, float w)
        {
            return new Pen(c, Math.Max(1f, w))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
        }

        static float Back(float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            const float c1 = 1.70158f;
            return 1f + (c1 + 1f) * (float)Math.Pow(t - 1f, 3) + c1 * (float)Math.Pow(t - 1f, 2);
        }

        struct Box
        {
            public float s, ox, oy;
            public Box(RectangleF r)
            {
                s = Math.Min(r.Width, r.Height) / 24f;
                ox = r.X + (r.Width - 24f * s) * 0.5f;
                oy = r.Y + (r.Height - 24f * s) * 0.5f;
            }
            public PointF P(float x, float y) { return new PointF(ox + x * s, oy + y * s); }
            public float X(float x) { return ox + x * s; }
            public float Y(float y) { return oy + y * s; }
            public float L(float u) { return u * s; }
        }

        // ---------- 均衡器（4 柱）----------
        public static void Eq(Graphics g, RectangleF box, Color c, float[] lv)
        {
            var b = new Box(box);
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float bw = 3.7f, gap = 2.5f;
            float total = 4 * bw + 3 * gap;
            float x0 = (24f - total) / 2f;
            using (var br = new SolidBrush(c))
            {
                for (int i = 0; i < 4; i++)
                {
                    float v = lv == null ? 0.35f : Math.Max(0f, Math.Min(1f, lv[i]));
                    float h = 4.4f + 15.0f * v;
                    var r = new RectangleF(b.X(x0 + i * (bw + gap)), b.Y(12f - h / 2f), b.L(bw), b.L(h));
                    using (var p = RRect(r, b.L(bw / 2f))) g.FillPath(br, p);
                }
            }
            g.SmoothingMode = old;
        }

        // ---------- 音符（暂停态）----------
        public static void MusicNote(Graphics g, RectangleF box, Color c)
        {
            var b = new Box(box);
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var br = new SolidBrush(c))
            using (var pen = Stroke(c, b.L(2.0f)))
            {
                g.DrawLine(pen, b.P(9.2f, 6.2f), b.P(9.2f, 16.0f));
                g.DrawLine(pen, b.P(18.2f, 4.4f), b.P(18.2f, 14.2f));
                g.DrawLine(pen, b.P(9.2f, 6.2f), b.P(18.2f, 4.4f));
                g.DrawLine(pen, b.P(9.2f, 8.9f), b.P(18.2f, 7.1f));
                g.FillEllipse(br, b.X(5.3f), b.Y(14.2f), b.L(6.6f), b.L(5.4f));
                g.FillEllipse(br, b.X(14.3f), b.Y(12.4f), b.L(6.6f), b.L(5.4f));
            }
            g.SmoothingMode = old;
        }

        // ---------- 四角星（AI / 完成待命）----------
        static void AddStar(GraphicsPath p, Box b, float cx, float cy, float r)
        {
            float k = 0.15f * r, m = 0.36f * r;
            p.StartFigure();
            p.AddBezier(b.P(cx, cy - r), b.P(cx + k, cy - m), b.P(cx + m, cy - k), b.P(cx + r, cy));
            p.AddBezier(b.P(cx + r, cy), b.P(cx + m, cy + k), b.P(cx + k, cy + m), b.P(cx, cy + r));
            p.AddBezier(b.P(cx, cy + r), b.P(cx - k, cy + m), b.P(cx - m, cy + k), b.P(cx - r, cy));
            p.AddBezier(b.P(cx - r, cy), b.P(cx - m, cy - k), b.P(cx - k, cy - m), b.P(cx, cy - r));
            p.CloseFigure();
        }

        public static void Sparkle(Graphics g, RectangleF box, Color c, float alpha = 1f, float scale = 1f)
        {
            var b = new Box(box);
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float a = Math.Max(0f, Math.Min(1f, alpha));
            int aa = (int)(c.A * a);
            if (aa > 0)
            {
                float sc = Math.Max(0.3f, scale);
                using (var br = new SolidBrush(Color.FromArgb(aa, c)))
                {
                    using (var p = new GraphicsPath()) { AddStar(p, b, 10.6f, 12.8f, 8.4f * sc); g.FillPath(br, p); }
                    using (var p = new GraphicsPath()) { AddStar(p, b, 19.4f, 4.8f, 3.6f * sc); g.FillPath(br, p); }
                }
            }
            g.SmoothingMode = old;
        }

        // ---------- 渐细拖尾圆弧（转圈 / 进度环共用）----------
        static void ArcComet(Graphics g, float cx, float cy, float R, float stroke, float startDeg, float sweepDeg, Color c)
        {
            // 底轨：很淡的整圈，说明“这是一个环在转”而不是散落弧线
            using (var pen = Stroke(Color.FromArgb(24, c), Math.Max(0.9f, stroke * 0.5f)))
                g.DrawEllipse(pen, cx - R, cy - R, R * 2, R * 2);

            int n = 44;
            var ptsOut = new PointF[n + 1];
            var ptsIn = new PointF[n + 1];
            for (int i = 0; i <= n; i++)
            {
                float t = i / (float)n;
                float ang = (startDeg + sweepDeg * t) * (float)Math.PI / 180f;
                float hw = stroke * (0.16f + 0.84f * t) * 0.5f;
                float cs = (float)Math.Cos(ang), sn = (float)Math.Sin(ang);
                ptsOut[i] = new PointF(cx + cs * (R + hw), cy + sn * (R + hw));
                ptsIn[i] = new PointF(cx + cs * (R - hw), cy + sn * (R - hw));
            }
            Array.Reverse(ptsIn);
            using (var p = new GraphicsPath())
            using (var br = new SolidBrush(c))
            {
                p.AddPolygon(ptsOut);
                p.AddPolygon(ptsIn);
                g.FillPath(br, p);
                float ha = (startDeg + sweepDeg) * (float)Math.PI / 180f;
                float hx = cx + (float)Math.Cos(ha) * R, hy = cy + (float)Math.Sin(ha) * R;
                g.FillEllipse(br, hx - stroke * 0.5f, hy - stroke * 0.5f, stroke, stroke);
            }
        }

        /// <summary>AI 状态：工作中是渐细拖尾环，待命/连接是呼吸四角星。</summary>
        public static void Spinner(Graphics g, Rectangle r, float width, Color c, bool spinning)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (spinning)
            {
                long now = Environment.TickCount64;
                float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
                float R = Math.Min(r.Width, r.Height) / 2f - width * 0.55f - 0.6f;
                if (R < 2f) R = 2f;
                float rot = (now % 960) / 960f * 360f;
                ArcComet(g, cx, cy, R, width, rot, 272f, Color.FromArgb(244, c));
            }
            else
            {
                if (g.SmoothingMode == SmoothingMode.AntiAlias) g.SmoothingMode = old;
                double ph = (Environment.TickCount64 % 1900) / 1900.0;
                float a = 0.60f + 0.40f * (float)(0.5 + 0.5 * Math.Sin(ph * Math.PI * 2));
                Sparkle(g, new RectangleF(r.X, r.Y, r.Width, r.Height), Color.FromArgb(244, c), a, 1f);
            }
            g.SmoothingMode = old;
        }

        /// <summary>完成徽标：实心圆底 + 深色对勾，按 draw(0..1) 两段画出。</summary>
        public static void CheckBadge(Graphics g, Rectangle r, Color c, bool small = false, float draw = 1f)
        {
            CheckBadge(g, new RectangleF(r.X, r.Y, r.Width, r.Height), c, small, draw);
        }

        public static void CheckBadge(Graphics g, RectangleF box, Color c, bool small, float draw)
        {
            float t = Math.Max(0f, Math.Min(1f, draw));
            if (t <= 0.01f) return;
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float d = Math.Min(box.Width, box.Height);
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f;
            float pop = small ? 1f : (0.80f + 0.20f * Back(Math.Min(1f, t / 0.55f)));
            float R = d / 2f * pop;
            int ca = (int)((small ? 224 : 246) * Math.Max(0f, Math.Min(1f, t * 2.4f)));
            using (var br = new SolidBrush(Color.FromArgb(ca, c)))
                g.FillEllipse(br, cx - R, cy - R, R * 2f, R * 2f);

            var ink = Color.FromArgb(20, 22, 28);
            float w = Math.Max(1.25f, d * (small ? 0.18f : 0.12f));
            using (var pen = Stroke(ink, w))
            {
                float ax = cx - d * 0.24f, ay = cy + d * 0.02f;
                float bx = cx - d * 0.05f, by = cy + d * 0.20f;
                float ex = cx + d * 0.25f, ey = cy - d * 0.18f;
                float k = Math.Max(0f, Math.Min(1f, (t - 0.12f) / 0.88f));
                if (k > 0.01f)
                {
                    if (k <= 0.42f)
                    {
                        float u = k / 0.42f;
                        g.DrawLine(pen, ax, ay, ax + (bx - ax) * u, ay + (by - ay) * u);
                    }
                    else
                    {
                        g.DrawLine(pen, ax, ay, bx, by);
                        float u = (k - 0.42f) / 0.58f;
                        g.DrawLine(pen, bx, by, bx + (ex - bx) * u, by + (ey - by) * u);
                    }
                }
            }
            g.SmoothingMode = old;
        }

        // ---------- 扬声器（音量）----------
        public static void Speaker(Graphics g, float cx, float cy, int v, Color c)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var body = new GraphicsPath())
            using (var br = new SolidBrush(Color.FromArgb(234, c)))
            using (var round = new Pen(Color.FromArgb(234, c), 2.4f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                body.AddPolygon(new[]
                {
                    new PointF(cx - 5.2f, cy - 3.2f),
                    new PointF(cx + 0.6f, cy - 8.4f),
                    new PointF(cx + 0.6f, cy + 8.4f),
                    new PointF(cx - 5.2f, cy + 3.2f)
                });
                g.FillPath(br, body);
                g.DrawPath(round, body);
                using (var box = RRect(new RectangleF(cx - 11.4f, cy - 3.2f, 6.4f, 6.4f), 2.2f))
                    g.FillPath(br, box);
            }
            if (v <= 0)
            {
                using (var pen = Stroke(Color.FromArgb(226, c), 2.0f))
                    g.DrawLine(pen, cx + 4.4f, cy - 4.8f, cx + 12.2f, cy + 4.8f);
            }
            else
            {
                long now = Environment.TickCount64;
                double ph = (now % 1600) / 1600.0;
                int waves = v >= 40 ? 2 : 1;
                for (int i = 0; i < waves; i++)
                {
                    float breathe = (float)(0.5 + 0.5 * Math.Sin(ph * Math.PI * 2 - i * 1.15));
                    int a = 150 + (int)(88 * breathe);
                    float r = 7.4f + i * 5.6f + 0.7f * breathe;
                    using (var pen = Stroke(Color.FromArgb(a, c), 2.0f))
                        g.DrawArc(pen, cx + 2.0f - r, cy - r, r * 2f, r * 2f, -46f, 92f);
                }
            }
            g.SmoothingMode = old;
        }

        // ---------- 铃铛（通知）----------
        public static void Bell(Graphics g, RectangleF box, Color c, float swingDeg = 0f)
        {
            var b = new Box(box);
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var st = g.Save();
            if (Math.Abs(swingDeg) > 0.01f)
            {
                g.TranslateTransform(b.X(12f), b.Y(4f));
                g.RotateTransform(swingDeg);
                g.TranslateTransform(-b.X(12f), -b.Y(4f));
            }
            using (var pen = Stroke(c, b.L(1.95f)))
            {
                using (var p = new GraphicsPath())
                {
                    p.AddBezier(b.P(5.4f, 17.0f), b.P(7.4f, 15.4f), b.P(7.2f, 12.4f), b.P(7.6f, 10.4f));
                    p.AddBezier(b.P(7.6f, 10.4f), b.P(8.0f, 6.9f), b.P(9.7f, 5.4f), b.P(12f, 5.4f));
                    p.AddBezier(b.P(12f, 5.4f), b.P(14.3f, 5.4f), b.P(16.0f, 6.9f), b.P(16.4f, 10.4f));
                    p.AddBezier(b.P(16.4f, 10.4f), b.P(16.8f, 12.4f), b.P(16.6f, 15.4f), b.P(18.6f, 17.0f));
                    p.AddBezier(b.P(18.6f, 17.0f), b.P(15.4f, 17.9f), b.P(8.6f, 17.9f), b.P(5.4f, 17.0f));
                    g.DrawPath(pen, p);
                }
                g.DrawLine(pen, b.P(12f, 3.6f), b.P(12f, 5.3f));
            }
            using (var br = new SolidBrush(c))
                g.FillEllipse(br, b.X(10.0f), b.Y(18.3f), b.L(4.0f), b.L(3.4f));
            g.Restore(st);
            g.SmoothingMode = old;
        }

        // ---------- 托盘落入（传送门 / 暂存）----------
        public static void TrayIn(Graphics g, RectangleF box, Color c)
        {
            var b = new Box(box);
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = Stroke(c, b.L(1.95f)))
            {
                using (var p = new GraphicsPath())
                {
                    p.AddLine(b.P(4.4f, 14.2f), b.P(4.4f, 18.0f));
                    p.AddBezier(b.P(4.4f, 18.0f), b.P(4.4f, 19.5f), b.P(5.4f, 20.4f), b.P(6.7f, 20.4f));
                    p.AddLine(b.P(6.7f, 20.4f), b.P(17.3f, 20.4f));
                    p.AddBezier(b.P(17.3f, 20.4f), b.P(18.6f, 20.4f), b.P(19.6f, 19.5f), b.P(19.6f, 18.0f));
                    p.AddLine(b.P(19.6f, 18.0f), b.P(19.6f, 14.2f));
                    g.DrawPath(pen, p);
                }
                double ph = (Environment.TickCount64 % 1400) / 1400.0;
                float bob = (float)(0.5 + 0.5 * Math.Sin(ph * Math.PI * 2));
                float dy = 0.4f + 0.9f * bob;
                g.DrawLine(pen, b.P(12f, 3.4f), b.P(12f, 12.2f + dy));
                g.DrawLine(pen, b.P(8.7f, 8.9f + dy), b.P(12f, 12.3f + dy));
                g.DrawLine(pen, b.P(15.3f, 8.9f + dy), b.P(12f, 12.3f + dy));
            }
            g.SmoothingMode = old;
        }

        // ---------- 手柄（游戏）----------
        public static void Gamepad(Graphics g, RectangleF box, Color c)
        {
            var b = new Box(box);
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = Stroke(c, b.L(1.95f)))
            {
                using (var p = new GraphicsPath())
                {
                    p.AddBezier(b.P(8.4f, 8.2f), b.P(4.2f, 8.2f), b.P(2.6f, 11.2f), b.P(3.2f, 14.6f));
                    p.AddBezier(b.P(3.2f, 14.6f), b.P(3.8f, 18.2f), b.P(6.4f, 19.4f), b.P(7.8f, 17.4f));
                    p.AddLine(b.P(7.8f, 17.4f), b.P(8.9f, 15.6f));
                    p.AddLine(b.P(8.9f, 15.6f), b.P(15.1f, 15.6f));
                    p.AddLine(b.P(15.1f, 15.6f), b.P(16.2f, 17.4f));
                    p.AddBezier(b.P(16.2f, 17.4f), b.P(17.6f, 19.4f), b.P(20.2f, 18.2f), b.P(20.8f, 14.6f));
                    p.AddBezier(b.P(20.8f, 14.6f), b.P(21.4f, 11.2f), b.P(19.8f, 8.2f), b.P(15.6f, 8.2f));
                    p.AddLine(b.P(15.6f, 8.2f), b.P(8.4f, 8.2f));
                    g.DrawPath(pen, p);
                }
                g.DrawLine(pen, b.P(7.2f, 11.9f), b.P(10.6f, 11.9f));
                g.DrawLine(pen, b.P(8.9f, 10.2f), b.P(8.9f, 13.6f));
            }
            using (var br = new SolidBrush(c))
            {
                g.FillEllipse(br, b.X(14.6f), b.Y(10.8f), b.L(2.4f), b.L(2.1f));
                g.FillEllipse(br, b.X(16.5f), b.Y(12.6f), b.L(2.4f), b.L(2.1f));
            }
            g.SmoothingMode = old;
        }

        // ---------- 仪表（性能）----------
        public static void Gauge(Graphics g, RectangleF box, Color c, float val01)
        {
            var b = new Box(box);
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = b.X(12f), cy = b.Y(13.0f), R = b.L(8.4f);
            using (var pen = Stroke(Color.FromArgb(96, c), b.L(1.6f)))
                g.DrawArc(pen, cx - R, cy - R, R * 2f, R * 2f, 150f, 240f);
            float vv = Math.Max(0f, Math.Min(1f, val01));
            using (var pen = Stroke(c, b.L(2.2f)))
                g.DrawArc(pen, cx - R, cy - R, R * 2f, R * 2f, 150f, Math.Max(6f, 240f * vv));
            float ang = (150f + 240f * vv) * (float)Math.PI / 180f;
            using (var pen = Stroke(c, b.L(1.9f)))
                g.DrawLine(pen,
                    cx - (float)Math.Cos(ang) * b.L(1.6f), cy - (float)Math.Sin(ang) * b.L(1.6f),
                    cx + (float)Math.Cos(ang) * R * 0.60f, cy + (float)Math.Sin(ang) * R * 0.60f);
            using (var br = new SolidBrush(c))
                g.FillEllipse(br, cx - b.L(1.7f), cy - b.L(1.7f), b.L(3.4f), b.L(3.4f));
            g.SmoothingMode = old;
        }

        // ---------- 闪电（加速 / 启动）----------
        public static void Bolt(Graphics g, RectangleF box, Color c)
        {
            var b = new Box(box);
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PointF[] pts =
            {
                b.P(13.8f, 2.4f), b.P(6.2f, 13.2f), b.P(11.2f, 13.2f),
                b.P(10.2f, 21.6f), b.P(17.8f, 10.6f), b.P(12.8f, 10.6f)
            };
            using (var p = new GraphicsPath())
            using (var br = new SolidBrush(c))
            using (var round = new Pen(c, b.L(1.7f)) { LineJoin = LineJoin.Round })
            {
                p.AddPolygon(pts);
                g.FillPath(br, p);
                g.DrawPath(round, p);
            }
            g.SmoothingMode = old;
        }

        // ---------- 内存芯片（清理）----------
        public static void MemoryChip(Graphics g, RectangleF box, Color c)
        {
            var b = new Box(box);
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var chip = new RectangleF(b.X(6.2f), b.Y(6.2f), b.L(11.6f), b.L(11.6f));
            using (var br = new SolidBrush(Color.FromArgb(30, c)))
            using (var p = RRect(chip, b.L(2.6f)))
                g.FillPath(br, p);
            using (var pen = Stroke(c, b.L(1.85f)))
            {
                using (var p = RRect(chip, b.L(2.6f))) g.DrawPath(pen, p);
                for (int i = 0; i < 3; i++)
                {
                    float t = 8.3f + i * 3.7f;
                    g.DrawLine(pen, b.P(t, 3.3f), b.P(t, 6.2f));
                    g.DrawLine(pen, b.P(t, 17.8f), b.P(t, 20.7f));
                }
            }
            // 三条“工作集”随清理节奏逐条收短
            long now = Environment.TickCount64;
            double ph = (now % 1400) / 1400.0;
            using (var br = new SolidBrush(c))
            {
                for (int i = 0; i < 3; i++)
                {
                    double p = Math.Max(0, Math.Min(1, ph * 1.35 - i * 0.16));
                    float w = 7.8f * (1f - 0.55f * (float)p);
                    float y = 9.2f + i * 2.7f;
                    var r = new RectangleF(b.X(12f - w / 2f), b.Y(y), b.L(w), b.L(1.55f));
                    using (var wp = RRect(r, b.L(0.78f))) g.FillPath(br, wp);
                }
            }
            g.SmoothingMode = old;
        }

        /// <summary>清理进度环：进行中是渐细旋转弧，完成是闭合整圈。</summary>
        public static void RingProgress(Graphics g, float cx, float cy, float radius, float stroke, bool done, Color c)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (done)
            {
                using (var pen = Stroke(Color.FromArgb(230, c), stroke))
                    g.DrawEllipse(pen, cx - radius, cy - radius, radius * 2f, radius * 2f);
            }
            else
            {
                long now = Environment.TickCount64;
                float rot = (now % 1300) / 1300f * 360f;
                ArcComet(g, cx, cy, radius, stroke, rot, 280f, Color.FromArgb(246, c));
            }
            g.SmoothingMode = old;
        }

        /// <summary>未完成徽标（ui180）：实心圆底 + 深色叉号，按 draw(0..1) 两笔画出，与完成对勾同一套弹入。</summary>
        public static void CrossBadge(Graphics g, Rectangle r, Color c, bool small = false, float draw = 1f)
        {
            CrossBadge(g, new RectangleF(r.X, r.Y, r.Width, r.Height), c, small, draw);
        }

        public static void CrossBadge(Graphics g, RectangleF box, Color c, bool small, float draw)
        {
            float t = Math.Max(0f, Math.Min(1f, draw));
            if (t <= 0.01f) return;
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float d = Math.Min(box.Width, box.Height);
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f;
            float pop = small ? 1f : (0.80f + 0.20f * Back(Math.Min(1f, t / 0.55f)));
            float R = d / 2f * pop;
            int ca = (int)((small ? 224 : 246) * Math.Max(0f, Math.Min(1f, t * 2.4f)));
            using (var br = new SolidBrush(Color.FromArgb(ca, c)))
                g.FillEllipse(br, cx - R, cy - R, R * 2f, R * 2f);

            var ink = Color.FromArgb(20, 22, 28);
            float w = Math.Max(1.25f, d * (small ? 0.18f : 0.125f));
            using (var pen = Stroke(ink, w))
            {
                float k1 = Math.Max(0f, Math.Min(1f, (t - 0.10f) / 0.45f));
                float k2 = Math.Max(0f, Math.Min(1f, (t - 0.48f) / 0.45f));
                float rx = d * 0.19f;
                if (k1 > 0.01f)
                    g.DrawLine(pen, cx - rx, cy - rx, cx - rx + 2f * rx * k1, cy - rx + 2f * rx * k1);
                if (k2 > 0.01f)
                    g.DrawLine(pen, cx + rx, cy - rx, cx + rx - 2f * rx * k2, cy - rx + 2f * rx * k2);
            }
            g.SmoothingMode = old;
        }

        // ---------- 解压压缩包（打包盒 + 向下箭头）----------
        public static void ArchiveBox(Graphics g, RectangleF box, Color c, float alpha = 1f)
        {
            if (box.Width < 2f || box.Height < 2f) return;
            var b = new Box(box);
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float a = Math.Max(0f, Math.Min(1f, alpha));
            int aa = (int)(c.A * a);
            if (aa <= 0) { g.SmoothingMode = old; return; }
            Color col = Color.FromArgb(aa, c);
            float w = Math.Max(1.15f, b.L(1.95f));
            using (var pen = Stroke(col, w))
            using (var br = new SolidBrush(col))
            {
                // 盒盖
                var lid = new RectangleF(b.X(3.2f), b.Y(4.6f), b.L(17.6f), b.L(4.2f));
                using (var lp = RRect(lid, b.L(1.4f))) g.DrawPath(pen, lp);
                // 盒身
                var body = new RectangleF(b.X(5.0f), b.Y(8.8f), b.L(14.0f), b.L(11.2f));
                using (var bp = RRect(body, b.L(1.5f))) g.DrawPath(pen, bp);
                // 向下解压箭头
                g.DrawLine(pen, b.P(12f, 11.2f), b.P(12f, 16.4f));
                g.DrawLine(pen, b.P(9.4f, 14.1f), b.P(12f, 16.7f));
                g.DrawLine(pen, b.P(14.6f, 14.1f), b.P(12f, 16.7f));
            }
            g.SmoothingMode = old;
        }
    }
}